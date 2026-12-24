using System.Security.Claims;
using Domain;
using Service;

namespace Web;

public record ApiKeyResponse(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt);
public record CreatedApiKeyResponse(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, string Key);

public static class ApiKeyEndpoints
{
    public static IEndpointRouteBuilder MapApiKeyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api-keys").RequireAuthorization();
        ApiKeyResponse ToResponse(ApiKey k) => new(k.Id, k.Name, k.Prefix, k.CreatedAt);

        group.MapGet("/", async (ClaimsPrincipal user, ApiKeyService keys, CancellationToken ct) =>
            (await keys.ListAsync(user.Id(), ct)).Select(ToResponse));

        // The only time the key's value is shown.
        group.MapPost("/", async (CreateApiKeyRequest req, ClaimsPrincipal user, ApiKeyService keys, CancellationToken ct) =>
        {
            var (key, value, errors) = await keys.CreateAsync(user.Id(), req, ct);
            return key is null
                ? Results.ValidationProblem(errors)
                : Results.Created($"/api-keys/{key.Id}", new CreatedApiKeyResponse(key.Id, key.Name, key.Prefix, key.CreatedAt, value!));
        });

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, ApiKeyService keys, CancellationToken ct) =>
            await keys.RevokeAsync(user.Id(), id, ct) ? Results.NoContent() : Results.NotFound());

        return app;
    }
}
