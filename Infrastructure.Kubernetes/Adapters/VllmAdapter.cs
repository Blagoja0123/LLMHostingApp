using Domain;

namespace Infrastructure.Kubernetes.Adapters;

public class VllmAdapter : IEngineAdapter
{
    public string Backend => "vllm";
    public (string, List<string>) BuildContainer(ModelDeployment d) =>
        ("vllm/vllm-openai:latest", new() {
            "--model", d.Model, "--port", "8000",
            "--max-model-len", d.MaxModelLen.ToString(),
            "--max-num-seqs", d.MaxConcurrency.ToString(),
            "--tensor-parallel-size", d.GpuCount.ToString() });
}

public class SimulatorAdapter : IEngineAdapter
{
    public string Backend => "sim";
    public (string, List<string>) BuildContainer(ModelDeployment d) =>
        ("ghcr.io/llm-d/llm-d-inference-sim:v0.8.2",
            new() { "--port", "8000", "--model", d.Model });
}