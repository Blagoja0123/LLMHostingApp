using Infrastructure.Kubernetes;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Repository;
using Service;
using Service.Orchestration;
using Web;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddRepository(builder.Configuration.GetConnectionString("Deployments")
    ?? throw new InvalidOperationException("ConnectionStrings:Deployments is not configured"));
builder.Services.AddSingleton(builder.Configuration.GetSection("Hosting").Get<HostingPolicy>() ?? new HostingPolicy());
builder.Services.AddScoped<DeploymentService>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<ApiKeyService>();

// Sign-in is a cookie. The API answers 401/403 instead of redirecting to a login page.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.SameSite = SameSiteMode.Strict;   // other sites can't send requests as the user
        o.ExpireTimeSpan = TimeSpan.FromDays(7);
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    });
builder.Services.AddAuthorization();
builder.Services.AddSingleton<DeploymentReconciler>();

// "Fake" runs the full state machine without a cluster.
if (builder.Configuration["Orchestrator"] == "Fake")
{
    builder.Services.AddSingleton<IInferenceOrchestrator, FakeOrchestrator>();
    builder.Services.AddSingleton<IGatewayKeyStore, FakeGatewayKeyStore>();
    builder.Services.AddSingleton<IHfTokenStore, FakeHfTokenStore>();
}
else
    builder.Services.AddKubernetesOrchestration(builder.Configuration);

builder.Services.AddHostedService<Reconciler>();
// Model lookups before deploying; redirects are followed by hand so the user's token survives them.
builder.Services.AddHttpClient<IModelCatalog, HuggingFaceCatalog>(c =>
    {
        c.BaseAddress = new Uri("https://huggingface.co/");
        c.Timeout = TimeSpan.FromSeconds(10);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
// First requests after Ready can be slow (CUDA graph capture, warmup); keep the proxy patient.
builder.Services.AddHttpClient(DeploymentEndpoints.GatewayClient, c => c.Timeout = TimeSpan.FromSeconds(120));

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<DeploymentsDbContext>().Database.MigrateAsync();
}

app.UseExceptionHandler();
app.UseDefaultFiles();   // "/" serves wwwroot/index.html, the demo UI
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.MapAuthEndpoints();
app.MapDeploymentEndpoints();
app.MapApiKeyEndpoints();
app.MapHfTokenEndpoints();

app.Run();
