using System.Security.Claims;
using Service;
using Service.Orchestration;

namespace Web;

public record HfTokenRequest(string Token);

/// <summary>The signed-in user's Hugging Face token. Write-only: the API only says whether one is set.</summary>
public static class HfTokenEndpoints
{
    public static IEndpointRouteBuilder MapHfTokenEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/hf-token").RequireAuthorization();

        group.MapGet("/", async (ClaimsPrincipal user, IHfTokenStore tokens, CancellationToken ct) =>
            new { configured = await tokens.GetAsync(user.Id(), ct) is not null });

        group.MapPut("/", async (HfTokenRequest req, ClaimsPrincipal user, IHfTokenStore tokens, IModelCatalog hub, CancellationToken ct) =>
        {
            var token = req.Token?.Trim() ?? "";
            if (!token.StartsWith("hf_") || token.Length > 200 || token.Any(char.IsWhiteSpace))
                return Invalid("That doesn't look like a Hugging Face token (they start with \"hf_\").");
            if (await hub.IsValidTokenAsync(token, ct) == false)
                return Invalid("Hugging Face rejected this token.");
            await tokens.SetAsync(user.Id(), token, ct);
            return Results.NoContent();
        });

        group.MapDelete("/", async (ClaimsPrincipal user, IHfTokenStore tokens, CancellationToken ct) =>
        {
            await tokens.RemoveAsync(user.Id(), ct);
            return Results.NoContent();
        });

        return app;
    }

    private static IResult Invalid(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["Token"] = [message] });
}
