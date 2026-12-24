using System.Net;
using System.Text;
using System.Text.Json;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Options;
using Service;
using Service.Orchestration;

namespace Infrastructure.Kubernetes;

/// <summary>
/// Keeps API keys in Secrets that Envoy Gateway reads: one per user ("llm-keys-{userId}", entry = key id → key)
/// plus "llm-keys-platform" with the app's own key. Envoy picks up changes within a second or two.
/// </summary>
public class KubernetesGatewayKeyStore(IKubernetes k8s, IOptions<KubernetesOptions> opt) : IGatewayKeyStore
{
    public const string PlatformSecret = "llm-keys-platform";
    private const string PlatformKeyId = "platform";
    private string Ns => opt.Value.Namespace;
    private string? _platformKey;

    public static string UserSecret(Guid userId) => $"llm-keys-{userId:N}";

    public async Task AddAsync(Guid userId, string keyId, string key, CancellationToken ct)
    {
        await EnsureUserSecretAsync(userId, ct);
        await PatchAsync(UserSecret(userId), keyId, Convert.ToBase64String(Encoding.UTF8.GetBytes(key)), ct);
    }

    public async Task RemoveAsync(Guid userId, string keyId, CancellationToken ct)
    {
        try { await PatchAsync(UserSecret(userId), keyId, null, ct); }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.NotFound) { }
    }

    public async Task<string> GetPlatformKeyAsync(CancellationToken ct)
    {
        if (_platformKey is not null) return _platformKey;
        await CreateIfMissingAsync(PlatformSecret, new Dictionary<string, string> { [PlatformKeyId] = ApiKeyService.NewKey() }, ct);
        var secret = await k8s.CoreV1.ReadNamespacedSecretAsync(PlatformSecret, Ns, cancellationToken: ct);
        return _platformKey = Encoding.UTF8.GetString(secret.Data[PlatformKeyId]);
    }

    /// <summary>A policy that references a missing Secret answers 500; an empty one correctly answers 401.</summary>
    public Task EnsureUserSecretAsync(Guid userId, CancellationToken ct) =>
        CreateIfMissingAsync(UserSecret(userId), [], ct);

    private async Task CreateIfMissingAsync(string name, Dictionary<string, string> values, CancellationToken ct)
    {
        var secret = new V1Secret {
            Metadata = new() { Name = name, Labels = new Dictionary<string, string> { ["app.kubernetes.io/managed-by"] = "llmhosting" } },
            StringData = values };
        try { await k8s.CoreV1.CreateNamespacedSecretAsync(secret, Ns, cancellationToken: ct); }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.Conflict) { }
    }

    // A merge patch changes one entry and leaves the others alone; null removes it.
    private Task PatchAsync(string name, string keyId, string? base64Value, CancellationToken ct) =>
        k8s.CoreV1.PatchNamespacedSecretAsync(
            new V1Patch(JsonSerializer.Serialize(new { data = new Dictionary<string, string?> { [keyId] = base64Value } }),
                        V1Patch.PatchType.MergePatch),
            name, Ns, cancellationToken: ct);
}
