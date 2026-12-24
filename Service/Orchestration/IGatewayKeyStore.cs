namespace Service.Orchestration;

/// <summary>The API keys the gateway accepts. Keys are stored only here; the database keeps their names.</summary>
public interface IGatewayKeyStore
{
    Task AddAsync(Guid userId, string keyId, string key, CancellationToken ct);
    Task RemoveAsync(Guid userId, string keyId, CancellationToken ct);   // no-op if it's already gone
    /// <summary>The app's own key, used by the chat proxy. Every deployment accepts it.</summary>
    Task<string> GetPlatformKeyAsync(CancellationToken ct);
}
