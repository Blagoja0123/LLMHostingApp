namespace Domain;

/// <summary>A user's key for calling their deployments through the gateway. The key itself lives only in the gateway.</summary>
public class ApiKey
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = default!;
    public string Prefix { get; set; } = default!;      // first characters of the key, so the user can tell keys apart
    public DateTimeOffset CreatedAt { get; set; }
}
