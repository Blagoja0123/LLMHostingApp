using System.Net;
using Domain;
using Infrastructure.Kubernetes.Adapters;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Options;
using Service.Orchestration;

namespace Infrastructure.Kubernetes;

public class KubernetesOrchestrator(IKubernetes k8s, IEnumerable<IEngineAdapter> adapters,
                                    KubernetesGatewayKeyStore keys, IOptions<KubernetesOptions> opt) : IInferenceOrchestrator
{
    private const string GatewayGroup = "gateway.networking.k8s.io";
    private const string EnvoyGatewayGroup = "gateway.envoyproxy.io";
    private const string EnginePort = "8000";
    private readonly KubernetesOptions _opt = opt.Value;
    private string Ns => _opt.Namespace;
    private static string Name(string id) => $"dep-{id}";

    public async Task ApplyAsync(ModelDeployment d, CancellationToken ct)
    {
        var adapter = adapters.Single(a => a.Backend == d.Backend);
        var engine = adapter.BuildContainer(d);
        var labels = new Dictionary<string, string> {
            ["app"] = Name(d.Id),
            ["app.kubernetes.io/managed-by"] = "llmhosting",
            ["llmhosting/deployment-id"] = d.Id };

        var deployment = new V1Deployment {
            Metadata = new() { Name = Name(d.Id), Labels = labels },
            Spec = new() {
                Replicas = 1,
                Selector = new() { MatchLabels = labels },
                Template = new() {
                    Metadata = new() { Labels = labels },
                    Spec = new() {
                        Containers = [ new V1Container {
                            Name = "engine", Image = engine.Image, Args = engine.Args,
                            Ports = [ new V1ContainerPort { ContainerPort = 8000, Name = "http" } ],
                            ReadinessProbe = new() {
                                HttpGet = new() { Path = engine.ReadinessPath, Port = EnginePort },
                                PeriodSeconds = 5 },
                            Resources = engine.RequiresGpu
                                ? new() { Limits = new Dictionary<string, ResourceQuantity> {
                                    ["nvidia.com/gpu"] = new(d.GpuCount.ToString()) } }
                                : null,
                            Env = engine.RequiresGpu ? BuildEnv(d) : null,
                            VolumeMounts = engine.RequiresGpu ? BuildMounts() : null
                        } ],
                        Volumes = engine.RequiresGpu ? BuildVolumes() : null } } } };

        var created = await CreateOrReadAsync(
            () => k8s.AppsV1.CreateNamespacedDeploymentAsync(deployment, Ns, cancellationToken: ct),
            () => k8s.AppsV1.ReadNamespacedDeploymentAsync(Name(d.Id), Ns, cancellationToken: ct));

        // Everything else is owned by the Deployment, so deleting it garbage-collects the rest.
        var owner = new V1OwnerReference { ApiVersion = "apps/v1", Kind = "Deployment",
                                           Name = created.Metadata.Name, Uid = created.Metadata.Uid, Controller = true };

        await CreateOrIgnoreAsync(() => k8s.CoreV1.CreateNamespacedServiceAsync(
            BuildService(d, labels, owner), Ns, cancellationToken: ct));

        // The gateway only lets through the owner's API keys and the app's own key (the chat proxy).
        // Created before the route, so the route is never reachable without it.
        await keys.GetPlatformKeyAsync(ct);
        if (d.OwnerId is { } ownerId) await keys.EnsureUserSecretAsync(ownerId, ct);
        await CreateOrIgnoreAsync(() => k8s.CustomObjects.CreateNamespacedCustomObjectAsync(
            BuildSecurityPolicy(d, labels, owner), EnvoyGatewayGroup, "v1alpha1", Ns, "securitypolicies", cancellationToken: ct));

        await CreateOrIgnoreAsync(() => k8s.CustomObjects.CreateNamespacedCustomObjectAsync(
            BuildRoute(d, labels, owner), GatewayGroup, "v1", Ns, "httproutes", cancellationToken: ct));
    }

    public async Task<RuntimeState> GetStateAsync(string id, CancellationToken ct)
    {
        V1Deployment dep;
        try { dep = await k8s.AppsV1.ReadNamespacedDeploymentAsync(Name(id), Ns, cancellationToken: ct); }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.NotFound)
        { return new(RuntimePhase.NotFound); }

        if (dep.Metadata.DeletionTimestamp is not null) return new(RuntimePhase.Starting, "Terminating");
        if (dep.Status?.ReadyReplicas >= 1) return new(RuntimePhase.Ready);

        // Surface useful failure reasons (ImagePullBackOff, CrashLoopBackOff, ...)
        var pods = await k8s.CoreV1.ListNamespacedPodAsync(Ns,
            labelSelector: $"llmhosting/deployment-id={id}", cancellationToken: ct);
        if (pods.Items.Count == 0) return new(RuntimePhase.Starting, "PodPending");

        var pod = pods.Items.OrderByDescending(p => p.Metadata.CreationTimestamp).First();
        var unschedulable = pod.Status?.Conditions?.FirstOrDefault(c => c is { Type: "PodScheduled", Status: "False" });
        if (unschedulable is not null)
            return new(RuntimePhase.Starting, $"{unschedulable.Reason}: {unschedulable.Message}");

        var container = pod.Status?.ContainerStatuses?.FirstOrDefault(s => s.Name == "engine");
        var waiting = container?.State?.Waiting;
        return waiting?.Reason switch {
            "ImagePullBackOff" or "ErrImagePull" or "InvalidImageName" or "CreateContainerConfigError"
                => new(RuntimePhase.Failed, $"{waiting.Reason}: {waiting.Message}"),
            "CrashLoopBackOff"
                => new(RuntimePhase.Failed, $"CrashLoopBackOff: {container!.LastState?.Terminated?.Reason} " +
                                            $"(exit {container.LastState?.Terminated?.ExitCode})"),
            null when container?.State?.Running is null => new(RuntimePhase.Starting, "ContainerCreating"),
            null => new(RuntimePhase.Starting),  // process running, model loading
            var reason => new(RuntimePhase.Starting, reason),
        };
    }

    public async Task<string> GetLogsAsync(string id, int tailLines, CancellationToken ct)
    {
        var pods = await k8s.CoreV1.ListNamespacedPodAsync(Ns,
            labelSelector: $"llmhosting/deployment-id={id}", cancellationToken: ct);
        var pod = pods.Items.OrderByDescending(p => p.Metadata.CreationTimestamp).FirstOrDefault();
        var engine = pod?.Status?.ContainerStatuses?.FirstOrDefault(s => s.Name == "engine");
        if (engine is null) return "";

        // A crash-looping engine is waiting to restart; the error is in its previous run.
        var previous = engine.State?.Running is null && engine.LastState?.Terminated is not null;
        try
        {
            using var stream = await k8s.CoreV1.ReadNamespacedPodLogAsync(pod!.Metadata.Name, Ns, container: "engine",
                tailLines: tailLines, previous: previous, cancellationToken: ct);
            return await new StreamReader(stream).ReadToEndAsync(ct);
        }
        catch (HttpOperationException e) when (e.Response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            return "";   // container still being created
        }
    }

    public async Task DeleteAsync(string id, CancellationToken ct)
    {
        try
        {
            await k8s.AppsV1.DeleteNamespacedDeploymentAsync(Name(id), Ns,
                propagationPolicy: "Background", cancellationToken: ct);
        }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.NotFound) { }
    }

    private bool HasCache => !string.IsNullOrEmpty(_opt.ModelCacheClaim);

    private List<V1EnvVar> BuildEnv(ModelDeployment d)
    {
        var env = new List<V1EnvVar>();
        // Downloads (and vLLM's compile cache) go to the shared volume, so the next start skips them.
        if (HasCache)
            env.AddRange([ new V1EnvVar { Name = "HF_HOME", Value = "/cache/huggingface" },
                           new V1EnvVar { Name = "XDG_CACHE_HOME", Value = "/cache" } ]);
        // The owner's token, for gated models. Optional: most models don't need one.
        if (d.OwnerId is { } ownerId)
            env.Add(new V1EnvVar { Name = "HF_TOKEN", ValueFrom = new() { SecretKeyRef = new() {
                Name = KubernetesHfTokenStore.SecretName(ownerId), Key = KubernetesHfTokenStore.TokenKey, Optional = true } } });
        return env;
    }

    private List<V1VolumeMount> BuildMounts() => HasCache
        ? [ new() { Name = "dshm", MountPath = "/dev/shm" }, new() { Name = "cache", MountPath = "/cache" } ]
        : [ new() { Name = "dshm", MountPath = "/dev/shm" } ];

    // GPU engines use shared memory for NCCL / tensor-parallel workers; the 64Mi default is too small.
    private List<V1Volume> BuildVolumes()
    {
        var volumes = new List<V1Volume> {
            new() { Name = "dshm", EmptyDir = new() { Medium = "Memory", SizeLimit = new ResourceQuantity(_opt.ShmSize) } } };
        if (HasCache)
            volumes.Add(new() { Name = "cache", PersistentVolumeClaim = new() { ClaimName = _opt.ModelCacheClaim } });
        return volumes;
    }

    private V1Service BuildService(ModelDeployment d, Dictionary<string, string> labels, V1OwnerReference owner) => new() {
        Metadata = new() { Name = Name(d.Id), Labels = labels, OwnerReferences = [owner] },
        Spec = new() {
            Type = "ClusterIP",
            Selector = labels,
            Ports = [ new V1ServicePort { Port = 80, TargetPort = EnginePort, Name = "http" } ] } };

    private Dictionary<string, object> BuildRoute(ModelDeployment d, Dictionary<string, string> labels, V1OwnerReference owner) => new() {
        ["apiVersion"] = $"{GatewayGroup}/v1",
        ["kind"] = "HTTPRoute",
        ["metadata"] = new V1ObjectMeta { Name = Name(d.Id), Labels = labels, OwnerReferences = [owner] },
        ["spec"] = new {
            parentRefs = new[] { new { name = _opt.GatewayName, @namespace = _opt.GatewayNamespace } },
            rules = new[] { new {
                matches = new[] { new { path = new { type = "PathPrefix", value = d.EndpointPath } } },
                filters = new[] { new {
                    type = "URLRewrite",
                    urlRewrite = new { path = new { type = "ReplacePrefixMatch", replacePrefixMatch = "/" } } } },
                backendRefs = new[] { new { name = Name(d.Id), port = 80 } } } } } };

    private static Dictionary<string, object> BuildSecurityPolicy(ModelDeployment d, Dictionary<string, string> labels,
                                                                  V1OwnerReference owner) => new() {
        ["apiVersion"] = $"{EnvoyGatewayGroup}/v1alpha1",
        ["kind"] = "SecurityPolicy",
        ["metadata"] = new V1ObjectMeta { Name = Name(d.Id), Labels = labels, OwnerReferences = [owner] },
        ["spec"] = new {
            targetRefs = new[] { new { group = GatewayGroup, kind = "HTTPRoute", name = Name(d.Id) } },
            apiKeyAuth = new {
                credentialRefs = (d.OwnerId is { } ownerId ? [KubernetesGatewayKeyStore.UserSecret(ownerId)] : Array.Empty<string>())
                    .Append(KubernetesGatewayKeyStore.PlatformSecret).Select(name => new { name }).ToArray(),
                // "Authorization: Bearer <key>", as OpenAI clients send it; Envoy strips the "Bearer ".
                extractFrom = new[] { new { headers = new[] { "Authorization" } } },
                sanitize = true } } };   // the engine never sees the key

    private static async Task CreateOrIgnoreAsync(Func<Task> create)
    {
        try { await create(); }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.Conflict) { }
    }

    private static async Task<T> CreateOrReadAsync<T>(Func<Task<T>> create, Func<Task<T>> read)
    {
        try { return await create(); }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.Conflict) { return await read(); }
    }
}
