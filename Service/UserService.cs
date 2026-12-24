using System.Security.Cryptography;
using Domain;
using Repository;

namespace Service;

public record Credentials(string Email, string Password);

public class UserService(IUserRepository repo)
{
    private const int Iterations = 600_000;   // PBKDF2-SHA256, OWASP's current recommendation

    /// <summary>Creates the account. Returns the user, or validation errors keyed by field.</summary>
    public async Task<(User? User, Dictionary<string, string[]> Errors)> RegisterAsync(Credentials c, CancellationToken ct)
    {
        var email = Normalize(c.Email);
        var errors = new Dictionary<string, string[]>();
        if (email.Length is 0 or > 256 || !email.Contains('@'))
            errors["Email"] = ["Enter a valid email address."];
        if (c.Password is null || c.Password.Length < 8)
            errors["Password"] = ["Password must be at least 8 characters."];
        if (errors.Count > 0) return (null, errors);

        var taken = new Dictionary<string, string[]> { ["Email"] = ["An account with this email already exists."] };
        if (await repo.GetByEmailAsync(email, ct) is not null) return (null, taken);
        var user = new User { Id = Guid.NewGuid(), Email = email, PasswordHash = Hash(c.Password!), CreatedAt = DateTimeOffset.UtcNow };
        return await repo.AddAsync(user, ct) ? (user, errors) : (null, taken);
    }

    /// <summary>The user if the email and password match, otherwise null.</summary>
    public async Task<User?> LoginAsync(Credentials c, CancellationToken ct)
    {
        var user = await repo.GetByEmailAsync(Normalize(c.Email), ct);
        return user is not null && Verify(c.Password ?? "", user.PasswordHash) ? user : null;
    }

    private static string Normalize(string? email) => (email ?? "").Trim().ToLowerInvariant();

    // Stored as "iterations.salt.hash", base64.
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('.');
        if (parts.Length != 3) return false;
        var salt = Convert.FromBase64String(parts[1]);
        var expected = Convert.FromBase64String(parts[2]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, int.Parse(parts[0]), HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
