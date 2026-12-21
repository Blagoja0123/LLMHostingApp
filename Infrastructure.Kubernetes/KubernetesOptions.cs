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
}
