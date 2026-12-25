namespace Service.Tests;

/// <summary>Answers every lookup with Result; Unknown by default, which skips the model checks.</summary>
public sealed class FakeCatalog : IModelCatalog
{
    public ModelLookup Result { get; set; } = new(ModelLookupStatus.Unknown);
    public string? LastToken { get; private set; }

    public Task<ModelLookup> LookupAsync(string model, string? hfToken, CancellationToken ct)
    {
        LastToken = hfToken;
        return Task.FromResult(Result);
    }

    public Task<bool?> IsValidTokenAsync(string hfToken, CancellationToken ct) => Task.FromResult<bool?>(true);
}
