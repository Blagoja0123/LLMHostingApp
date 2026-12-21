using Domain;
using Repository;

namespace Service;

public record CreateDeploymentRequest(string Model, string Backend, int MaxModelLen, int MaxConcurrency, int GpuCount);

public record CreateDeploymentResult(ModelDeployment? Deployment, Dictionary<string, string[]> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

public class DeploymentService(IDeploymentRepository repo)
{
    public static readonly string[] Backends = ["vllm", "sglang", "trtllm", "sim"];
    public static readonly string[] GpuBackends = ["vllm", "sglang", "trtllm"];

    public async Task<CreateDeploymentResult> CreateAsync(CreateDeploymentRequest req, CancellationToken ct)
    {
        var errors = Validate(req);
        if (errors.Count > 0) return new(null, errors);

        var now = DateTimeOffset.UtcNow;
        var d = new ModelDeployment
        {
            Id = ModelDeployment.NewId(),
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

    public Task<List<ModelDeployment>> ListAsync(CancellationToken ct) => repo.ListAsync(ct);

    /// <summary>Marks the deployment for deletion; the reconciler tears it down. False if it doesn't exist.</summary>
    public async Task<bool> RequestDeleteAsync(string id, CancellationToken ct)
    {
        var d = await repo.GetAsync(id, ct);
        if (d is null || d.Status == DeploymentStatus.Deleted) return false;
        if (d.Status != DeploymentStatus.Deleting)
        {
            d.SetStatus(DeploymentStatus.Deleting);
            await repo.SaveChangesAsync(ct);
        }
        return true;
    }

    private static Dictionary<string, string[]> Validate(CreateDeploymentRequest req)
    {
        var errors = new Dictionary<string, string[]>();
        void Error(string field, string message) => errors[field] = [message];

        if (string.IsNullOrWhiteSpace(req.Model) || req.Model.Length > 256)
            Error(nameof(req.Model), "Model is required (max 256 chars), e.g. \"Qwen/Qwen2.5-0.5B-Instruct\".");
        if (!Backends.Contains(req.Backend))
            Error(nameof(req.Backend), $"Backend must be one of: {string.Join(", ", Backends)}.");
        if (req.MaxModelLen is < 256 or > 1_048_576)
            Error(nameof(req.MaxModelLen), "MaxModelLen must be between 256 and 1048576 tokens.");
        if (req.MaxConcurrency is < 1 or > 1024)
            Error(nameof(req.MaxConcurrency), "MaxConcurrency must be between 1 and 1024.");

        if (GpuBackends.Contains(req.Backend) && (req.GpuCount < 1 || req.GpuCount > 8 || (req.GpuCount & (req.GpuCount - 1)) != 0))
            Error(nameof(req.GpuCount),
                $"GpuCount must be 1, 2, 4 or 8 for GPU backends ({string.Join(", ", GpuBackends)}) (tensor parallelism).");
        if (req.Backend == "sim" && req.GpuCount != 0)
            Error(nameof(req.GpuCount), "GpuCount must be 0 for the sim backend.");

        return errors;
    }
}
