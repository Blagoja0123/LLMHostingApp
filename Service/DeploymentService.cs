using System.Text.RegularExpressions;
using Domain;
using Repository;
using Service.Orchestration;

namespace Service;

public record CreateDeploymentRequest(string Model, string Backend, int MaxModelLen, int MaxConcurrency, int GpuCount);

public record CreateDeploymentResult(ModelDeployment? Deployment, Dictionary<string, string[]> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

public enum ActionResult { Accepted, NotFound, Conflict, OverQuota }

public partial class DeploymentService(IDeploymentRepository repo, HostingPolicy policy,
                                       IModelCatalog catalog, IHfTokenStore hfTokens)
{
    public static readonly string[] Backends = ["vllm", "sglang", "trtllm", "sim"];
    public static readonly string[] GpuBackends = ["vllm", "sglang", "trtllm"];

    public async Task<CreateDeploymentResult> CreateAsync(CreateDeploymentRequest req, Guid ownerId, CancellationToken ct)
    {
        var errors = Validate(req);
        if (errors.Count == 0) await CheckLimitsAsync(req, ownerId, errors, ct);
        if (errors.Count == 0 && GpuBackends.Contains(req.Backend)) await CheckModelAsync(req, ownerId, errors, ct);
        if (errors.Count > 0) return new(null, errors);

        var now = DateTimeOffset.UtcNow;
        var d = new ModelDeployment
        {
            Id = ModelDeployment.NewId(),
            OwnerId = ownerId,
            Model = req.Model.Trim(),
            Backend = req.Backend,
            MaxModelLen = req.MaxModelLen,
            MaxConcurrency = req.MaxConcurrency,
            GpuCount = req.GpuCount,
            Status = DeploymentStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await repo.AddAsync(d, ct);
        return new(d, errors);
    }

    public Task<ModelDeployment?> GetAsync(string id, CancellationToken ct) => repo.GetAsync(id, ct);

    public Task<List<ModelDeployment>> ListAsync(Guid ownerId, CancellationToken ct) => repo.ListAsync(ownerId, ct);

    /// <summary>Marks the deployment for deletion; the reconciler tears it down. False if it doesn't exist.</summary>
    public async Task<bool> RequestDeleteAsync(string id, CancellationToken ct) =>
        await ChangeStatusAsync(id, _ => DeploymentStatus.Deleting, ct) == ActionResult.Accepted;

    /// <summary>Releases the GPUs but keeps the deployment, so it can be started again.</summary>
    public Task<ActionResult> RequestStopAsync(string id, CancellationToken ct) =>
        ChangeStatusAsync(id, s => s switch
        {
            DeploymentStatus.Deleting => null,
            DeploymentStatus.Stopped => s,
            _ => DeploymentStatus.Stopping,
        }, ct);

    /// <summary>Starts a stopped deployment or retries a failed one. No effect if it is already starting or running.</summary>
    public async Task<ActionResult> RequestStartAsync(string id, CancellationToken ct)
    {
        // A stopped deployment holds no GPUs; starting it must stay within the owner's limit.
        if (await repo.GetAsync(id, ct) is { Status: DeploymentStatus.Stopped, OwnerId: { } owner } d
            && GpusInUse(await repo.ListAsync(owner, ct)) + d.GpuCount > policy.MaxGpusPerUser)
            return ActionResult.OverQuota;

        return await ChangeStatusAsync(id, s => s switch
        {
            DeploymentStatus.Deleting or DeploymentStatus.Stopping => null,
            DeploymentStatus.Stopped => DeploymentStatus.Pending,
            DeploymentStatus.Failed => DeploymentStatus.Restarting,   // clear the failed runtime first
            _ => s,
        }, ct);
    }

    private static int GpusInUse(IEnumerable<ModelDeployment> mine) =>
        mine.Where(d => d.Status is not (DeploymentStatus.Stopped or DeploymentStatus.Deleted)).Sum(d => d.GpuCount);

    private async Task CheckLimitsAsync(CreateDeploymentRequest req, Guid ownerId, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var mine = await repo.ListAsync(ownerId, ct);
        if (mine.Count >= policy.MaxDeploymentsPerUser)
            errors["Quota"] = [$"You have {mine.Count} deployments, the most allowed. Delete one first."];
        else if (GpusInUse(mine) + req.GpuCount > policy.MaxGpusPerUser)
            errors["GpuCount"] = [$"Your deployments already use {GpusInUse(mine)} of your {policy.MaxGpusPerUser} GPU(s). " +
                                  "Stop or delete one first."];
    }

    /// <summary>The model must exist and be accessible, and (when GPU memory is configured) fit.</summary>
    private async Task CheckModelAsync(CreateDeploymentRequest req, Guid ownerId, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var model = req.Model.Trim();
        var lookup = await catalog.LookupAsync(model, await hfTokens.GetAsync(ownerId, ct), ct);
        var error = lookup.Status switch
        {
            ModelLookupStatus.NotFound => $"\"{model}\" wasn't found on Hugging Face (or it's private and your token can't see it).",
            ModelLookupStatus.NoAccess => $"\"{model}\" is gated. Accept its license on Hugging Face and save your Hugging Face token here.",
            ModelLookupStatus.Found when policy.GpuMemoryGiB is { } gib => ModelFit.Check(lookup.Spec!, req.MaxModelLen, req.GpuCount, gib),
            _ => null,
        };
        if (error is not null) errors[nameof(req.Model)] = [error];
    }

    /// <param name="next">The status to move to: the same one if there is nothing to do, null if not allowed.</param>
    private async Task<ActionResult> ChangeStatusAsync(string id, Func<DeploymentStatus, DeploymentStatus?> next, CancellationToken ct)
    {
        var d = await repo.GetAsync(id, ct);
        while (d is not null && d.Status != DeploymentStatus.Deleted)
        {
            if (next(d.Status) is not { } target) return ActionResult.Conflict;
            if (target == d.Status) return ActionResult.Accepted;
            d.SetStatus(target);
            if (await repo.SaveChangesAsync(ct)) return ActionResult.Accepted;
            // The reconciler got in first and d now has its values: decide again.
        }
        return ActionResult.NotFound;
    }

    /// <summary>Hugging Face id: "name" or "org/name". Can't start with "-", which an engine would read as a flag.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*(/[A-Za-z0-9][A-Za-z0-9._-]*)?\z")]
    private static partial Regex ModelIdRegex();

    private Dictionary<string, string[]> Validate(CreateDeploymentRequest req)
    {
        var errors = new Dictionary<string, string[]>();
        void Error(string field, string message) => errors[field] = [message];

        if (string.IsNullOrWhiteSpace(req.Model) || req.Model.Length > 256)
            Error(nameof(req.Model), "Model is required (max 256 chars), e.g. \"Qwen/Qwen2.5-0.5B-Instruct\".");
        else if (!ModelIdRegex().IsMatch(req.Model.Trim()))
            Error(nameof(req.Model), "Model must be a Hugging Face id, e.g. \"Qwen/Qwen2.5-0.5B-Instruct\".");
        if (!Backends.Contains(req.Backend))
            Error(nameof(req.Backend), $"Backend must be one of: {string.Join(", ", Backends)}.");
        if (req.MaxModelLen is < 256 or > 1_048_576)
            Error(nameof(req.MaxModelLen), "MaxModelLen must be between 256 and 1048576 tokens.");
        if (req.MaxConcurrency is < 1 or > 1024)
            Error(nameof(req.MaxConcurrency), "MaxConcurrency must be between 1 and 1024.");

        if (GpuBackends.Contains(req.Backend) && (req.GpuCount < 1 || req.GpuCount > 8 || (req.GpuCount & (req.GpuCount - 1)) != 0))
            Error(nameof(req.GpuCount),
                $"GpuCount must be 1, 2, 4 or 8 for GPU backends ({string.Join(", ", GpuBackends)}) (tensor parallelism).");
        else if (req.GpuCount > policy.MaxGpus)
            Error(nameof(req.GpuCount), $"GpuCount can't exceed the {policy.MaxGpus} GPU(s) available for hosting.");
        if (req.Backend == "sim" && req.GpuCount != 0)
            Error(nameof(req.GpuCount), "GpuCount must be 0 for the sim backend.");

        return errors;
    }
}
