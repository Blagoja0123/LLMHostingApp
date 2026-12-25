using Domain;

namespace Infrastructure.Kubernetes.Adapters;

public class SglangAdapter : IEngineAdapter
{
    public string Backend => "sglang";

    // The image's ENTRYPOINT (nvidia_entrypoint.sh) sets up CUDA compat libs, then execs its args,
    // so the launcher goes in args rather than overriding the command.
    // SGLang binds 127.0.0.1 by default; 0.0.0.0 is required for the probe and Service to reach it.
    public EngineContainer BuildContainer(ModelDeployment d) =>
        new("lmsysorg/sglang:v0.5.19-cu129", [
            "python3", "-m", "sglang.launch_server",
            "--model-path", d.Model, "--host", "0.0.0.0", "--port", "8000",
            "--context-length", d.MaxModelLen.ToString(),
            "--max-running-requests", d.MaxConcurrency.ToString(),
            "--tp-size", d.GpuCount.ToString(),
            "--enable-metrics" ],   // Prometheus /metrics, off by default
            ReadinessPath: "/health",   // 200 only once weights are loaded and warmup is done
            RequiresGpu: true);
}
