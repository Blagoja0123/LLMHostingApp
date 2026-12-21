using Domain;

namespace Infrastructure.Kubernetes.Adapters;

public class TrtllmAdapter : IEngineAdapter
{
    public string Backend => "trtllm";

    // Like SGLang, the NGC image's ENTRYPOINT (nvidia_entrypoint.sh) execs its args, so the launcher goes in args.
    // The PyTorch backend loads Hugging Face checkpoints directly: no separate engine-build step.
    public EngineContainer BuildContainer(ModelDeployment d) =>
        new("nvcr.io/nvidia/tensorrt-llm/release:1.3.0", [
            "trtllm-serve", d.Model, "--host", "0.0.0.0", "--port", "8000",
            "--backend", "pytorch",
            "--max_seq_len", d.MaxModelLen.ToString(),
            "--max_batch_size", d.MaxConcurrency.ToString(),
            "--tp_size", d.GpuCount.ToString() ],
            ReadinessPath: "/health",
            RequiresGpu: true);
}
