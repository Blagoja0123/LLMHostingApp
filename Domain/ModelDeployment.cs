namespace Domain;

public enum DeploymentStatus
{
    Pending, Provisioning, Loading, Ready, Failed, Deleting, Deleted,
    Stopping, Stopped,   // GPUs released, configuration kept
    Restarting           // old runtime being torn down, then Pending
}

public class ModelDeployment
{
    public const int MaxStatusReasonLength = 1024;

    public string Id { get; set; } = default!;        // short slug, e.g. "a1b2c3d4", used in k8s names
    public Guid? OwnerId { get; set; }                // the User who created it
    public string Model { get; set; } = default!;
    public string Backend { get; set; } = "vllm";     // "vllm" | "sglang" | "trtllm" | "sim"
    public int MaxModelLen { get; set; }
    public int MaxConcurrency { get; set; }
    public int GpuCount { get; set; }
    public DeploymentStatus Status { get; set; }
    public string? StatusReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string EndpointPath => $"/d/{Id}";

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>Does nothing if neither value changes, so UpdatedAt is the time of the last real change.</summary>
    public void SetStatus(DeploymentStatus status, string? reason = null)
    {
        if (reason?.Length > MaxStatusReasonLength) reason = reason[..MaxStatusReasonLength];
        if (Status == status && StatusReason == reason) return;
        Status = status;
        StatusReason = reason;
        // Postgres stores microseconds; drop the rest so the value still matches as a concurrency token.
        var now = DateTimeOffset.UtcNow;
        UpdatedAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
