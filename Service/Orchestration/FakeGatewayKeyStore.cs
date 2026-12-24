using System.Collections.Concurrent;

namespace Service.Orchestration;

/// <summary>In-memory key store for running without a cluster.</summary>
public class FakeGatewayKeyStore : IGatewayKeyStore
{
    private readonly string _platformKey = ApiKeyService.NewKey();
    public ConcurrentDictionary<string, string> Keys { get; } = new();   // "userId/keyId" → key

    public Task AddAsync(Guid userId, string keyId, string key, CancellationToken ct)
    {
        Keys[$"{userId}/{keyId}"] = key;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Guid userId, string keyId, CancellationToken ct)
    {
        Keys.TryRemove($"{userId}/{keyId}", out _);
        return Task.CompletedTask;
    }

    public Task<string> GetPlatformKeyAsync(CancellationToken ct) => Task.FromResult(_platformKey);
}
