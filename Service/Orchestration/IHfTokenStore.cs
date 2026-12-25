namespace Service.Orchestration;

/// <summary>Each user's Hugging Face token, given to their engines (gated models) and used to look up models.</summary>
public interface IHfTokenStore
{
    Task<string?> GetAsync(Guid userId, CancellationToken ct);
    Task SetAsync(Guid userId, string token, CancellationToken ct);
    Task RemoveAsync(Guid userId, CancellationToken ct);
}
