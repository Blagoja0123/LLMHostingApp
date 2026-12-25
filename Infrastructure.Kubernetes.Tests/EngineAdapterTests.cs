using Domain;
using Infrastructure.Kubernetes.Adapters;

namespace Infrastructure.Kubernetes.Tests;

public class EngineAdapterTests
{
    private static ModelDeployment Deployment(string backend, int gpus) => new()
    {
        Id = "abc12345", Model = "Qwen/Qwen2.5-0.5B-Instruct", Backend = backend,
        MaxModelLen = 4096, MaxConcurrency = 8, GpuCount = gpus,
    };

    [Fact]
    public void Sglang_maps_config_to_sglang_flags_and_binds_all_interfaces()
    {
        var c = new SglangAdapter().BuildContainer(Deployment("sglang", 2));

        Assert.Equal("lmsysorg/sglang:v0.5.19-cu129", c.Image);
        Assert.Equal([
            "python3", "-m", "sglang.launch_server",
            "--model-path", "Qwen/Qwen2.5-0.5B-Instruct", "--host", "0.0.0.0", "--port", "8000",
            "--context-length", "4096", "--max-running-requests", "8", "--tp-size", "2", "--enable-metrics" ], c.Args);
        Assert.Equal("/health", c.ReadinessPath);
        Assert.True(c.RequiresGpu);
    }

    [Fact]
    public void Sglang_does_not_use_vllm_only_flags()
    {
        var args = new SglangAdapter().BuildContainer(Deployment("sglang", 1)).Args;

        Assert.DoesNotContain("--model", args);
        Assert.DoesNotContain("--max-model-len", args);
        Assert.DoesNotContain("--max-num-seqs", args);
    }

    [Fact]
    public void Trtllm_maps_config_to_trtllm_serve_flags_on_pytorch_backend()
    {
        var c = new TrtllmAdapter().BuildContainer(Deployment("trtllm", 2));

        Assert.Equal("nvcr.io/nvidia/tensorrt-llm/release:1.3.0", c.Image);
        Assert.Equal([
            "bash", "-c", TrtllmAdapter.Launcher, "trtllm-serve",
            "Qwen/Qwen2.5-0.5B-Instruct", "--host", "0.0.0.0", "--port", "8000",
            "--backend", "pytorch",
            "--max_seq_len", "4096", "--max_batch_size", "8", "--tp_size", "2" ], c.Args);
        Assert.Equal("/health", c.ReadinessPath);
        Assert.True(c.RequiresGpu);
    }

    [Fact]
    public void Trtllm_does_not_use_other_engines_flags()
    {
        var args = new TrtllmAdapter().BuildContainer(Deployment("trtllm", 1)).Args;

        Assert.DoesNotContain("--model", args);
        Assert.DoesNotContain("--model-path", args);
        Assert.DoesNotContain("--max-num-seqs", args);
        Assert.DoesNotContain("--tp-size", args);
    }

    [Fact]
    public void Vllm_maps_config_to_vllm_flags()
    {
        var c = new VllmAdapter().BuildContainer(Deployment("vllm", 4));

        Assert.Equal([
            "--model", "Qwen/Qwen2.5-0.5B-Instruct", "--port", "8000",
            "--max-model-len", "4096", "--max-num-seqs", "8", "--tensor-parallel-size", "4" ], c.Args);
        Assert.Equal("/v1/models", c.ReadinessPath);
        Assert.True(c.RequiresGpu);
    }

    [Fact]
    public void Simulator_needs_no_gpu()
    {
        var c = new SimulatorAdapter().BuildContainer(Deployment("sim", 0));

        Assert.Equal("ghcr.io/llm-d/llm-d-inference-sim:v0.8.2", c.Image);
        Assert.Equal(["--port", "8000", "--model", "Qwen/Qwen2.5-0.5B-Instruct"], c.Args);
        Assert.Equal("/v1/models", c.ReadinessPath);
        Assert.False(c.RequiresGpu);
    }
}
