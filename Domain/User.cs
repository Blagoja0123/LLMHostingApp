namespace Domain;

public class User
{
    public Guid Id { get; set; }
    public string Email { get; set; } = default!;          // stored lowercase
    public string PasswordHash { get; set; } = default!;
    public DateTimeOffset CreatedAt { get; set; }
}
