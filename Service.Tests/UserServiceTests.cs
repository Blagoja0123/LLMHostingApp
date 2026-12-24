using Domain;
using Repository;

namespace Service.Tests;

public class UserServiceTests
{
    private sealed class InMemoryUsers : IUserRepository
    {
        private readonly List<User> _items = [];
        public Task<User?> GetByEmailAsync(string email, CancellationToken ct) => Task.FromResult(_items.FirstOrDefault(u => u.Email == email));
        public Task<bool> AddAsync(User user, CancellationToken ct)
        {
            if (_items.Any(u => u.Email == user.Email)) return Task.FromResult(false);
            _items.Add(user);
            return Task.FromResult(true);
        }
    }

    private readonly UserService _users = new(new InMemoryUsers());

    [Fact]
    public async Task Register_then_login_with_any_email_casing()
    {
        var (user, errors) = await _users.RegisterAsync(new(" Ana@Example.com ", "correct horse"), default);

        Assert.Empty(errors);
        Assert.Equal("ana@example.com", user!.Email);
        Assert.NotEqual("correct horse", user.PasswordHash);
        Assert.Equal(user.Id, (await _users.LoginAsync(new("ANA@example.com", "correct horse"), default))?.Id);
    }

    [Fact]
    public async Task Login_fails_with_wrong_password_or_unknown_email()
    {
        await _users.RegisterAsync(new("ana@example.com", "correct horse"), default);

        Assert.Null(await _users.LoginAsync(new("ana@example.com", "wrong horse"), default));
        Assert.Null(await _users.LoginAsync(new("bob@example.com", "correct horse"), default));
    }

    [Fact]
    public async Task Email_can_only_be_registered_once()
    {
        await _users.RegisterAsync(new("ana@example.com", "correct horse"), default);
        var (user, errors) = await _users.RegisterAsync(new("ANA@example.com", "another one"), default);

        Assert.Null(user);
        Assert.Contains("Email", errors.Keys);
    }

    [Theory]
    [InlineData("not-an-email", "long enough", "Email")]
    [InlineData("ana@example.com", "short", "Password")]
    public async Task Invalid_credentials_are_rejected(string email, string password, string field)
    {
        var (user, errors) = await _users.RegisterAsync(new(email, password), default);

        Assert.Null(user);
        Assert.Contains(field, errors.Keys);
    }

    [Fact]
    public void Same_password_hashes_differently_each_time()
    {
        var a = UserService.Hash("correct horse");
        var b = UserService.Hash("correct horse");

        Assert.NotEqual(a, b);
        Assert.True(UserService.Verify("correct horse", a));
        Assert.True(UserService.Verify("correct horse", b));
    }
}
