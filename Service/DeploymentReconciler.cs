using Domain;
using Microsoft.Extensions.Logging;
using Repository;
using Service.Orchestration;

namespace Service;

/// <summary>
/// Drives every deployment towards its desired state:
/// Pending → Provisioning → Loading → Ready (or Failed); Stopping → Stopped; Restarting → Pending; Deleting → Deleted.
/// Ready deployments stay monitored, and failed ones give their GPUs back after a retention period.
/// </summary>
public class DeploymentReconciler(IInferenceOrchestrator orchestrator, HostingPolicy policy, ILogger<DeploymentReconciler> log)
{
    // Failed deployments already torn down. Lost on restart, which only repeats an idempotent delete.
    private readonly HashSet<string> _released = [];
    // Running deployments applied again since this process started (see ObserveAsync).
    private readonly HashSet<string> _synced = [];

    public async Task ReconcileAllAsync(IDeploymentRepository repo, CancellationToken ct)
    {
        var active = await repo.GetActiveAsync(ct);

        // Taken up front: a restart that becomes Pending in this pass is applied in the next one, not right after teardown.
        var pending = active.Where(d => d.Status == DeploymentStatus.Pending).OrderBy(d => d.CreatedAt).ToList();

        // Everything already admitted goes first, so the queue sees up-to-date GPU usage.
        foreach (var d in active.Except(pending).ToList())
            await StepAsync(repo, d, () => ReconcileAsync(d, ct), ct);

        // Oldest first. A deployment that doesn't fit holds back younger GPU deployments, so large ones can't starve.
        var free = policy.MaxGpus - active.Where(HoldsGpus).Sum(d => d.GpuCount);
        var queueBlocked = false;
        foreach (var d in pending)
        {
            if (d.GpuCount > 0 && (queueBlocked || d.GpuCount > free))
            {
                queueBlocked = true;
                await StepAsync(repo, d, () =>
                {
                    d.SetStatus(DeploymentStatus.Pending, $"Queued: waiting for {d.GpuCount} GPU(s)");
                    return Task.CompletedTask;
                }, ct);
                continue;
            }

            free -= d.GpuCount;   // reserved even if this attempt fails: some objects may exist
            await StepAsync(repo, d, async () =>
            {
                await orchestrator.ApplyAsync(d, ct);
                d.SetStatus(DeploymentStatus.Provisioning);
            }, ct);
        }
    }

    private bool HoldsGpus(ModelDeployment d) => d.Status switch
    {
        DeploymentStatus.Pending or DeploymentStatus.Stopped or DeploymentStatus.Deleted => false,
        DeploymentStatus.Failed => !_released.Contains(d.Id),
        _ => true,
    };

    /// <summary>Runs one step and saves its outcome. An error only affects this deployment; the next pass retries.</summary>
    private async Task StepAsync(IDeploymentRepository repo, ModelDeployment d, Func<Task> step, CancellationToken ct)
    {
        var before = (d.Status, d.StatusReason);
        try
        {
            await step();
            if (before == (d.Status, d.StatusReason)) return;

            var (status, reason) = (d.Status, d.StatusReason);
            if (await repo.SaveChangesAsync(ct))
                log.LogInformation("Deployment {Id}: {From} → {To} {Reason}", d.Id, before.Status, status, reason);
            else
                log.LogInformation("Deployment {Id} was changed by a user meanwhile; now {Status}", d.Id, d.Status);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Reconciling deployment {Id} ({Status}) failed; will retry", d.Id, before.Status);
        }
    }

    private async Task ReconcileAsync(ModelDeployment d, CancellationToken ct)
    {
        if (d.Status != DeploymentStatus.Failed) _released.Remove(d.Id);

        switch (d.Status)
        {
            case DeploymentStatus.Provisioning or DeploymentStatus.Loading or DeploymentStatus.Ready:
                await ObserveAsync(d, ct);
                break;

            case DeploymentStatus.Failed:
                if (!_released.Contains(d.Id) && Age(d) >= policy.FailedRetention && await TearDownAsync(d, ct))
                    _released.Add(d.Id);
                break;

            case DeploymentStatus.Stopping:
                if (await TearDownAsync(d, ct) && Age(d) >= policy.TeardownGrace)
                    d.SetStatus(DeploymentStatus.Stopped);
                break;

            case DeploymentStatus.Restarting:
                if (await TearDownAsync(d, ct) && Age(d) >= policy.TeardownGrace)
                    d.SetStatus(DeploymentStatus.Pending);
                break;

            case DeploymentStatus.Deleting:
                if (await TearDownAsync(d, ct))
                    d.SetStatus(DeploymentStatus.Deleted);
                break;
        }
    }

    private async Task ObserveAsync(ModelDeployment d, CancellationToken ct)
    {
        var state = await orchestrator.GetStateAsync(d.Id, ct);

        // Once per run: Apply is idempotent and adds objects introduced after the deployment was created,
        // such as the gateway's SecurityPolicy.
        if (state.Phase != RuntimePhase.NotFound && !_synced.Contains(d.Id))
        {
            await orchestrator.ApplyAsync(d, ct);
            _synced.Add(d.Id);
        }
        switch (state.Phase)
        {
            case RuntimePhase.NotFound:   // objects vanished (or Apply never landed): recreate
                await orchestrator.ApplyAsync(d, ct);
                d.SetStatus(DeploymentStatus.Provisioning);
                break;
            case RuntimePhase.Ready:
                d.SetStatus(DeploymentStatus.Ready);
                return;
            case RuntimePhase.Failed:
                d.SetStatus(DeploymentStatus.Failed, state.Reason);
                return;
            case RuntimePhase.Starting when state.Reason is null:
                d.SetStatus(DeploymentStatus.Loading);
                break;
            case RuntimePhase.Starting:
                d.SetStatus(DeploymentStatus.Provisioning, state.Reason);
                break;
        }

        // UpdatedAt only moves when the status or reason changes, so this measures time without progress.
        var waitingForGpu = state.Reason?.StartsWith("Unschedulable", StringComparison.Ordinal) == true;
        var timeout = d.Status == DeploymentStatus.Loading ? policy.LoadingTimeout : policy.ProvisioningTimeout;
        if (!waitingForGpu && Age(d) >= timeout)
            d.SetStatus(DeploymentStatus.Failed, $"Timed out: no progress in {d.Status} for {timeout}. {d.StatusReason}".TrimEnd());
    }

    /// <summary>True once the runtime objects are gone.</summary>
    private async Task<bool> TearDownAsync(ModelDeployment d, CancellationToken ct)
    {
        await orchestrator.DeleteAsync(d.Id, ct);
        return (await orchestrator.GetStateAsync(d.Id, ct)).Phase == RuntimePhase.NotFound;
    }

    private static TimeSpan Age(ModelDeployment d) => DateTimeOffset.UtcNow - d.UpdatedAt;
}
