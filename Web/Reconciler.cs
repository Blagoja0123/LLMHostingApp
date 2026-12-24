using Repository;
using Service;

namespace Web;

/// <summary>Runs a <see cref="DeploymentReconciler"/> pass every few seconds.</summary>
public class Reconciler(IServiceScopeFactory scopes, DeploymentReconciler reconciler, ILogger<Reconciler> log)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await reconciler.ReconcileAllAsync(scope.ServiceProvider.GetRequiredService<IDeploymentRepository>(), ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Reconcile pass failed"); }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
