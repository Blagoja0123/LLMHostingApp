namespace Infrastructure.Kubernetes;

public class KubernetesOptions
{
    public const string Section = "Kubernetes";

    /// <summary>Namespace the per-deployment objects are created in (must match the Gateway's for the default listener).</summary>
    public string Namespace { get; set; } = "default";
    public string GatewayName { get; set; } = "llm-gateway";
    public string GatewayNamespace { get; set; } = "default";
    /// <summary>Size of the in-memory /dev/shm volume given to GPU engines (counts against the pod's memory).</summary>
    public string ShmSize { get; set; } = "16Gi";
    /// <summary>PVC shared by all GPU engines as their download cache (HF_HOME), so models are fetched once.
    /// Empty = no cache: every start downloads the model again.</summary>
    public string ModelCacheClaim { get; set; } = "llm-model-cache";
}
