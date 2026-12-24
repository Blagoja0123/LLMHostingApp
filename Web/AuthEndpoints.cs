using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Domain;
using Service;

namespace Web;

public record UserResponse(Guid Id, string Email);

public static class AuthEndpoints
{
    public static Guid Id(this ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth");

        group.MapPost("/register", async (Credentials c, UserService users, HttpContext http, CancellationToken ct) =>
        {
            var (user, errors) = await users.RegisterAsync(c, ct);
            if (user is null) return Results.ValidationProblem(errors);
            await SignIn(http, user);
            return Results.Ok(new UserResponse(user.Id, user.Email));
        });

        group.MapPost("/login", async (Credentials c, UserService users, HttpContext http, CancellationToken ct) =>
        {
            if (await users.LoginAsync(c, ct) is not { } user)
                return Results.Problem("Wrong email or password.", statusCode: StatusCodes.Status401Unauthorized);
            await SignIn(http, user);
            return Results.Ok(new UserResponse(user.Id, user.Email));
        });

        group.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync();
            return Results.NoContent();
        });

        group.MapGet("/me", (ClaimsPrincipal user) => new UserResponse(user.Id(), user.Identity!.Name!))
             .RequireAuthorization();

        return app;
    }

    private static Task SignIn(HttpContext http, User user) =>
        http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Name, user.Email)],
            CookieAuthenticationDefaults.AuthenticationScheme)));
}
