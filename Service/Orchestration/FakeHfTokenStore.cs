using System.Collections.Concurrent;

namespace Service.Orchestration;

public class FakeHfTokenStore : IHfTokenStore
{
    private readonly ConcurrentDictionary<Guid, string> _tokens = new();

    public Task<string?> GetAsync(Guid userId, CancellationToken ct) => Task.FromResult(_tokens.GetValueOrDefault(userId));

    public Task SetAsync(Guid userId, string token, CancellationToken ct)
    {
        _tokens[userId] = token;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Guid userId, CancellationToken ct)
    {
        _tokens.TryRemove(userId, out _);
        return Task.CompletedTask;
    }
}
