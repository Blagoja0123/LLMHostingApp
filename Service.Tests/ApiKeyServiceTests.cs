using Domain;
using Repository;
using Service.Orchestration;

namespace Service.Tests;

public class ApiKeyServiceTests
{
    private sealed class InMemoryKeys : IApiKeyRepository
    {
        public List<ApiKey> Items { get; } = [];
        public bool FailNextAdd { get; set; }
        public Task AddAsync(ApiKey key, CancellationToken ct)
        {
            if (FailNextAdd) throw new InvalidOperationException("db down");
            Items.Add(key);
            return Task.CompletedTask;
        }
        public Task<ApiKey?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(Items.FirstOrDefault(k => k.Id == id));
        public Task<List<ApiKey>> ListAsync(Guid userId, CancellationToken ct) => Task.FromResult(Items.Where(k => k.UserId == userId).ToList());
        public Task DeleteAsync(ApiKey key, CancellationToken ct) { Items.Remove(key); return Task.CompletedTask; }
    }

    private readonly InMemoryKeys _repo = new();
    private readonly FakeGatewayKeyStore _gateway = new();
    private readonly ApiKeyService _keys;
    private readonly Guid _ana = Guid.NewGuid(), _bob = Guid.NewGuid();

    public ApiKeyServiceTests() => _keys = new(_repo, _gateway);

    [Fact]
    public async Task Created_key_reaches_the_gateway_but_not_the_database()
    {
        var (key, value, errors) = await _keys.CreateAsync(_ana, new("laptop"), default);

        Assert.Empty(errors);
        Assert.StartsWith("llm_", value);
        Assert.Equal(value![..12], key!.Prefix);
        Assert.Equal(value, _gateway.Keys[$"{_ana}/{key.Id:N}"]);
        Assert.Single(_repo.Items);
    }

    [Fact]
    public async Task Revoke_removes_the_key_from_the_gateway()
    {
        var (key, _, _) = await _keys.CreateAsync(_ana, new("laptop"), default);

        Assert.True(await _keys.RevokeAsync(_ana, key!.Id, default));
        Assert.Empty(_gateway.Keys);
        Assert.Empty(_repo.Items);
    }

    [Fact]
    public async Task Users_cannot_revoke_each_others_keys()
    {
        var (key, _, _) = await _keys.CreateAsync(_ana, new("laptop"), default);

        Assert.False(await _keys.RevokeAsync(_bob, key!.Id, default));
        Assert.Single(_gateway.Keys);
        Assert.Empty(await _keys.ListAsync(_bob, default));
    }

    [Theory]
    [InlineData("")] [InlineData("   ")]
    public async Task Name_is_required(string name)
    {
        var (key, _, errors) = await _keys.CreateAsync(_ana, new(name), default);

        Assert.Null(key);
        Assert.Contains("Name", errors.Keys);
    }

    [Fact]
    public async Task Keys_per_user_are_limited()
    {
        for (var i = 0; i < ApiKeyService.MaxKeysPerUser; i++)
            await _keys.CreateAsync(_ana, new($"k{i}"), default);

        Assert.Null((await _keys.CreateAsync(_ana, new("one too many"), default)).Key);
        Assert.NotNull((await _keys.CreateAsync(_bob, new("bob's first"), default)).Key);
    }

    [Fact]
    public async Task Gateway_key_is_removed_again_if_saving_fails()
    {
        _repo.FailNextAdd = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _keys.CreateAsync(_ana, new("laptop"), default));
        Assert.Empty(_gateway.Keys);
    }
}
