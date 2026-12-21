namespace Domain;

public enum DeploymentStatus { Pending, Provisioning, Loading, Ready, Failed, Deleting, Deleted }

public class ModelDeployment
{
    public string Id { get; set; } = default!;        // short slug, e.g. "a1b2c3d4", used in k8s names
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

    public void SetStatus(DeploymentStatus status, string? reason = null)
    {
        Status = status;
        StatusReason = reason;
        UpdatedAt = DateTimeOffset.UtcNow;
    }
}
