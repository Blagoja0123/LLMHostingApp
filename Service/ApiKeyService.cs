using System.Security.Cryptography;
using Domain;
using Repository;
using Service.Orchestration;

namespace Service;

public record CreateApiKeyRequest(string Name);

public class ApiKeyService(IApiKeyRepository repo, IGatewayKeyStore gateway)
{
    public const int MaxKeysPerUser = 10;

    public static string NewKey() => "llm_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    public Task<List<ApiKey>> ListAsync(Guid userId, CancellationToken ct) => repo.ListAsync(userId, ct);

    /// <summary>Creates a key. Its value is returned only here: it's never stored in the database.</summary>
    public async Task<(ApiKey? Key, string? Value, Dictionary<string, string[]> Errors)> CreateAsync(
        Guid userId, CreateApiKeyRequest req, CancellationToken ct)
    {
        var name = (req.Name ?? "").Trim();
        if (name.Length is 0 or > 64)
            return (null, null, new() { ["Name"] = ["Name is required (max 64 chars)."] });
        if ((await repo.ListAsync(userId, ct)).Count >= MaxKeysPerUser)
            return (null, null, new() { ["Name"] = [$"You can have at most {MaxKeysPerUser} keys. Revoke one first."] });

        var value = NewKey();
        var key = new ApiKey { Id = Guid.NewGuid(), UserId = userId, Name = name, Prefix = value[..12], CreatedAt = DateTimeOffset.UtcNow };
        await gateway.AddAsync(userId, GatewayId(key), value, ct);
        try { await repo.AddAsync(key, ct); }
        catch
        {
            await gateway.RemoveAsync(userId, GatewayId(key), CancellationToken.None);   // don't leave a key nobody can see
            throw;
        }
        return (key, value, []);
    }

    /// <summary>False if the key doesn't exist or belongs to someone else.</summary>
    public async Task<bool> RevokeAsync(Guid userId, Guid id, CancellationToken ct)
    {
        if (await repo.GetAsync(id, ct) is not { } key || key.UserId != userId) return false;
        await gateway.RemoveAsync(userId, GatewayId(key), ct);   // stop it working before forgetting it
        await repo.DeleteAsync(key, ct);
        return true;
    }

    private static string GatewayId(ApiKey key) => key.Id.ToString("N");
}
