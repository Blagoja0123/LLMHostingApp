using Domain;
using Repository;
using Service.Orchestration;

namespace Web;

/// <summary>
/// Drives every non-terminal deployment towards its desired state:
/// Pending → Provisioning → Loading → Ready (or Failed); Deleting → Deleted.
/// </summary>
public class Reconciler(IServiceScopeFactory scopes, IInferenceOrchestrator orchestrator, ILogger<Reconciler> log)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try { await ReconcileAllAsync(ct); }
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Reconcile pass failed"); }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task ReconcileAllAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IDeploymentRepository>();

        foreach (var d in await repo.GetActiveAsync(ct))
        {
            var before = (d.Status, d.StatusReason);
            try { await ReconcileAsync(d, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Reconciling deployment {Id} ({Status}) failed; will retry", d.Id, d.Status);
                continue;
            }

            if (before == (d.Status, d.StatusReason)) continue;
            log.LogInformation("Deployment {Id}: {From} → {To} {Reason}", d.Id, before.Status, d.Status, d.StatusReason);
            await repo.SaveChangesAsync(ct);
        }
    }

    private async Task ReconcileAsync(ModelDeployment d, CancellationToken ct)
    {
        switch (d.Status)
        {
            case DeploymentStatus.Pending:
                await orchestrator.ApplyAsync(d, ct);
                d.SetStatus(DeploymentStatus.Provisioning);
                break;

            case DeploymentStatus.Provisioning or DeploymentStatus.Loading:
                var state = await orchestrator.GetStateAsync(d.Id, ct);
                switch (state.Phase)
                {
                    case RuntimePhase.NotFound:   // objects vanished (or Apply never landed): recreate
                        await orchestrator.ApplyAsync(d, ct);
                        d.SetStatus(DeploymentStatus.Provisioning);
                        break;
                    case RuntimePhase.Ready:
                        d.SetStatus(DeploymentStatus.Ready);
                        break;
                    case RuntimePhase.Failed:
                        d.SetStatus(DeploymentStatus.Failed, state.Reason);
                        break;
                    case RuntimePhase.Starting when state.Reason is null:
                        d.SetStatus(DeploymentStatus.Loading);
                        break;
                    case RuntimePhase.Starting:
                        d.SetStatus(DeploymentStatus.Provisioning, state.Reason);
                        break;
                }
                break;

            case DeploymentStatus.Deleting:
                await orchestrator.DeleteAsync(d.Id, ct);
                if ((await orchestrator.GetStateAsync(d.Id, ct)).Phase == RuntimePhase.NotFound)
                    d.SetStatus(DeploymentStatus.Deleted);
                break;
        }
    }
}
