using Domain;
using Service;

namespace Web;

public record DeploymentResponse(
    string Id, string Model, string Backend, int MaxModelLen, int MaxConcurrency, int GpuCount,
    string Status, string? StatusReason, string Endpoint, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public static class DeploymentEndpoints
{
    public static IEndpointRouteBuilder MapDeploymentEndpoints(this IEndpointRouteBuilder app)
    {
        var gatewayUrl = app.ServiceProvider.GetRequiredService<IConfiguration>()["Gateway:PublicBaseUrl"]?.TrimEnd('/')
                         ?? "http://localhost:8888";
        DeploymentResponse ToResponse(ModelDeployment d) => new(
            d.Id, d.Model, d.Backend, d.MaxModelLen, d.MaxConcurrency, d.GpuCount,
            d.Status.ToString(), d.StatusReason, $"{gatewayUrl}{d.EndpointPath}/v1", d.CreatedAt, d.UpdatedAt);

        var group = app.MapGroup("/deployments");

        group.MapPost("/", async (CreateDeploymentRequest req, DeploymentService svc, CancellationToken ct) =>
        {
            var result = await svc.CreateAsync(req, ct);
            return result.IsValid
                ? Results.Accepted($"/deployments/{result.Deployment!.Id}", ToResponse(result.Deployment))
                : Results.ValidationProblem(result.Errors);
        });

        group.MapGet("/", async (DeploymentService svc, CancellationToken ct) =>
            (await svc.ListAsync(ct)).Select(ToResponse));

        group.MapGet("/{id}", async (string id, DeploymentService svc, CancellationToken ct) =>
            await svc.GetAsync(id, ct) is { } d ? Results.Ok(ToResponse(d)) : Results.NotFound());

        group.MapDelete("/{id}", async (string id, DeploymentService svc, CancellationToken ct) =>
            await svc.RequestDeleteAsync(id, ct) ? Results.Accepted($"/deployments/{id}") : Results.NotFound());

        return app;
    }
}
