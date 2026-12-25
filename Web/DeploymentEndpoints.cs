using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Domain;
using Service;
using Service.Orchestration;

namespace Web;

public record DeploymentResponse(
    string Id, string Model, string Backend, int MaxModelLen, int MaxConcurrency, int GpuCount,
    string Status, string? StatusReason, string Endpoint, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public record ChatRequest(string Prompt, int? MaxTokens);
public record ChatResponse(string Reply, JsonNode? Usage, long LatencyMs);

public static class DeploymentEndpoints
{
    public const string GatewayClient = "gateway";

    public static IEndpointRouteBuilder MapDeploymentEndpoints(this IEndpointRouteBuilder app)
    {
        var gatewayUrl = app.ServiceProvider.GetRequiredService<IConfiguration>()["Gateway:PublicBaseUrl"]?.TrimEnd('/')
                         ?? "http://localhost:8888";
        string BaseUrl(ModelDeployment d) => $"{gatewayUrl}{d.EndpointPath}/v1";
        DeploymentResponse ToResponse(ModelDeployment d) => new(
            d.Id, d.Model, d.Backend, d.MaxModelLen, d.MaxConcurrency, d.GpuCount,
            d.Status.ToString(), d.StatusReason, BaseUrl(d), d.CreatedAt, d.UpdatedAt);

        // Every route needs a signed-in user, who only ever sees their own deployments.
        var group = app.MapGroup("/deployments").RequireAuthorization();

        // Someone else's deployment looks the same as a missing one.
        async Task<ModelDeployment?> Mine(string id, ClaimsPrincipal user, DeploymentService svc, CancellationToken ct) =>
            await svc.GetAsync(id, ct) is { } d && d.OwnerId == user.Id() ? d : null;

        group.MapPost("/", async (CreateDeploymentRequest req, ClaimsPrincipal user, DeploymentService svc, CancellationToken ct) =>
        {
            var result = await svc.CreateAsync(req, user.Id(), ct);
            return result.IsValid
                ? Results.Accepted($"/deployments/{result.Deployment!.Id}", ToResponse(result.Deployment))
                : Results.ValidationProblem(result.Errors);
        });

        group.MapGet("/", async (ClaimsPrincipal user, DeploymentService svc, CancellationToken ct) =>
            (await svc.ListAsync(user.Id(), ct)).Select(ToResponse));

        group.MapGet("/{id}", async (string id, ClaimsPrincipal user, DeploymentService svc, CancellationToken ct) =>
            await Mine(id, user, svc, ct) is { } d ? Results.Ok(ToResponse(d)) : Results.NotFound());

        group.MapDelete("/{id}", async (string id, ClaimsPrincipal user, DeploymentService svc, CancellationToken ct) =>
            await Mine(id, user, svc, ct) is not null && await svc.RequestDeleteAsync(id, ct)
                ? Results.Accepted($"/deployments/{id}") : Results.NotFound());

        group.MapPost("/{id}/stop", async (string id, ClaimsPrincipal user, DeploymentService svc, CancellationToken ct) =>
            await Mine(id, user, svc, ct) is null ? Results.NotFound() : ToResult(id, await svc.RequestStopAsync(id, ct)));

        // Starts a stopped deployment or retries a failed one.
        group.MapPost("/{id}/start", async (string id, ClaimsPrincipal user, DeploymentService svc, CancellationToken ct) =>
            await Mine(id, user, svc, ct) is null ? Results.NotFound() : ToResult(id, await svc.RequestStartAsync(id, ct)));

        group.MapGet("/{id}/logs", async (string id, int? tail, ClaimsPrincipal user, DeploymentService svc,
                                          IInferenceOrchestrator orchestrator, CancellationToken ct) =>
            await Mine(id, user, svc, ct) is null
                ? Results.NotFound()
                : Results.Text(await orchestrator.GetLogsAsync(id, Math.Clamp(tail ?? 200, 10, 2000), ct)));

        // The engine's Prometheus metrics, fetched through the gateway like chat and boiled down to a few numbers.
        group.MapGet("/{id}/metrics", async (string id, ClaimsPrincipal user, DeploymentService svc,
                                             IGatewayKeyStore keys, IHttpClientFactory http, CancellationToken ct) =>
        {
            if (await Mine(id, user, svc, ct) is not { } d) return Results.NotFound();
            if (d.Status != DeploymentStatus.Ready)
                return Results.Problem($"Deployment is {d.Status}, not Ready.", statusCode: StatusCodes.Status409Conflict);

            using var request = new HttpRequestMessage(HttpMethod.Get, $"{gatewayUrl}{d.EndpointPath}{EngineMetrics.PathFor(d.Backend)}");
            request.Headers.Authorization = new("Bearer", await keys.GetPlatformKeyAsync(ct));
            try
            {
                using var res = await http.CreateClient(GatewayClient).SendAsync(request, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                return res.IsSuccessStatusCode
                    ? Results.Ok(EngineMetrics.FromPrometheus(text))
                    : Results.Problem($"Engine returned {(int)res.StatusCode} for its metrics.", statusCode: StatusCodes.Status502BadGateway);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return Results.Problem($"Gateway unreachable at {gatewayUrl}: {e.Message}", statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // Proxies one chat turn through the gateway, so browsers needn't reach it (or deal with CORS).
        group.MapPost("/{id}/chat", async (string id, ChatRequest req, ClaimsPrincipal user, DeploymentService svc,
                                           IGatewayKeyStore keys, IHttpClientFactory http, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Prompt))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["Prompt"] = ["Prompt is required."] });
            if (await Mine(id, user, svc, ct) is not { } d) return Results.NotFound();
            if (d.Status != DeploymentStatus.Ready)
                return Results.Problem($"Deployment is {d.Status}, not Ready.", statusCode: StatusCodes.Status409Conflict);

            var body = new {
                model = d.Model,
                messages = new[] { new { role = "user", content = req.Prompt } },
                max_tokens = Math.Clamp(req.MaxTokens ?? 256, 1, 4096) };
            // The gateway requires an API key; the app uses its own, which every deployment accepts.
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl(d)}/chat/completions") { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new("Bearer", await keys.GetPlatformKeyAsync(ct));
            var sw = Stopwatch.StartNew();
            HttpResponseMessage res;
            try { res = await http.CreateClient(GatewayClient).SendAsync(request, ct); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return Results.Problem($"Gateway unreachable at {gatewayUrl}: {e.Message}", statusCode: StatusCodes.Status502BadGateway);
            }

            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                return Results.Problem($"Engine returned {(int)res.StatusCode}: {text}", statusCode: StatusCodes.Status502BadGateway);

            var json = JsonNode.Parse(text);
            var reply = json?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
            return Results.Ok(new ChatResponse(reply, json?["usage"]?.DeepClone(), sw.ElapsedMilliseconds));
        });

        return app;
    }

    private static IResult ToResult(string id, ActionResult result) => result switch
    {
        ActionResult.Accepted => Results.Accepted($"/deployments/{id}"),
        ActionResult.NotFound => Results.NotFound(),
        ActionResult.OverQuota => Results.Problem("Starting it would exceed your GPU limit. Stop or delete another deployment first.",
                                                  statusCode: StatusCodes.Status409Conflict),
        _ => Results.Problem("The deployment is still being stopped or deleted.", statusCode: StatusCodes.Status409Conflict),
    };
}
