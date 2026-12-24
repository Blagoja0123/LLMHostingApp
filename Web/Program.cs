using Infrastructure.Kubernetes;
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
builder.Services.AddSingleton<DeploymentReconciler>();

// "Fake" runs the full state machine without a cluster.
if (builder.Configuration["Orchestrator"] == "Fake")
    builder.Services.AddSingleton<IInferenceOrchestrator, FakeOrchestrator>();
else
    builder.Services.AddKubernetesOrchestration(builder.Configuration);

builder.Services.AddHostedService<Reconciler>();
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
app.MapDeploymentEndpoints();

app.Run();
