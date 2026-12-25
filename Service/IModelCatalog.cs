namespace Service;

public enum ModelLookupStatus { Found, NotFound, NoAccess, Unknown }

/// <summary>Spec is set when Status is Found. Unknown means the catalog couldn't be reached: don't block on it.</summary>
public record ModelLookup(ModelLookupStatus Status, ModelSpec? Spec = null);

public interface IModelCatalog
{
    Task<ModelLookup> LookupAsync(string model, string? hfToken, CancellationToken ct);
    /// <summary>Null if it couldn't be checked.</summary>
    Task<bool?> IsValidTokenAsync(string hfToken, CancellationToken ct);
}
