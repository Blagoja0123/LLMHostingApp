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
builder.Services.AddScoped<DeploymentService>();

// "Fake" runs the full state machine without a cluster.
if (builder.Configuration["Orchestrator"] == "Fake")
    builder.Services.AddSingleton<IInferenceOrchestrator, FakeOrchestrator>();
else
    builder.Services.AddKubernetesOrchestration(builder.Configuration);

builder.Services.AddHostedService<Reconciler>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<DeploymentsDbContext>().Database.MigrateAsync();
}

app.UseExceptionHandler();
app.MapDeploymentEndpoints();

app.Run();
