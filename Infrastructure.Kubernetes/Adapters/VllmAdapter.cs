using Domain;

namespace Infrastructure.Kubernetes.Adapters;

public class VllmAdapter : IEngineAdapter
{
    public string Backend => "vllm";
    public EngineContainer BuildContainer(ModelDeployment d) =>
        new("vllm/vllm-openai:latest", [
            "--model", d.Model, "--port", "8000",
            "--max-model-len", d.MaxModelLen.ToString(),
            "--max-num-seqs", d.MaxConcurrency.ToString(),
            "--tensor-parallel-size", d.GpuCount.ToString() ],
            RequiresGpu: true);
}

public class SimulatorAdapter : IEngineAdapter
{
    public string Backend => "sim";
    public EngineContainer BuildContainer(ModelDeployment d) =>
        new("ghcr.io/llm-d/llm-d-inference-sim:v0.8.2",
            [ "--port", "8000", "--model", d.Model ]);
}
