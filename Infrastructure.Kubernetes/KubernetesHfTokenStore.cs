using System.Net;
using System.Text;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Options;
using Service.Orchestration;

namespace Infrastructure.Kubernetes;

/// <summary>One Secret per user, "llm-hf-{userId}" with key "token"; engines read it as HF_TOKEN.</summary>
public class KubernetesHfTokenStore(IKubernetes k8s, IOptions<KubernetesOptions> opt) : IHfTokenStore
{
    public const string TokenKey = "token";
    private string Ns => opt.Value.Namespace;

    public static string SecretName(Guid userId) => $"llm-hf-{userId:N}";

    public async Task<string?> GetAsync(Guid userId, CancellationToken ct)
    {
        try
        {
            var secret = await k8s.CoreV1.ReadNamespacedSecretAsync(SecretName(userId), Ns, cancellationToken: ct);
            return secret.Data?.TryGetValue(TokenKey, out var value) == true ? Encoding.UTF8.GetString(value) : null;
        }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    public async Task SetAsync(Guid userId, string token, CancellationToken ct)
    {
        var secret = new V1Secret {
            Metadata = new() { Name = SecretName(userId),
                               Labels = new Dictionary<string, string> { ["app.kubernetes.io/managed-by"] = "llmhosting" } },
            StringData = new Dictionary<string, string> { [TokenKey] = token } };
        try { await k8s.CoreV1.CreateNamespacedSecretAsync(secret, Ns, cancellationToken: ct); }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.Conflict)
        {
            await k8s.CoreV1.ReplaceNamespacedSecretAsync(secret, SecretName(userId), Ns, cancellationToken: ct);
        }
    }

    public async Task RemoveAsync(Guid userId, CancellationToken ct)
    {
        try { await k8s.CoreV1.DeleteNamespacedSecretAsync(SecretName(userId), Ns, cancellationToken: ct); }
        catch (HttpOperationException e) when (e.Response.StatusCode == HttpStatusCode.NotFound) { }
    }
}
