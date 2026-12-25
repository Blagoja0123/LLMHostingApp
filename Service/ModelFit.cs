namespace Service;

/// <summary>What's needed to estimate a model's GPU memory: parameter counts by dtype and the attention shape.</summary>
public record ModelSpec(Dictionary<string, long> ParametersByDtype, int? Layers = null, int? KvHeads = null, int? HeadDim = null);

public static class ModelFit
{
    private const double GiB = 1024 * 1024 * 1024;
    private const double RuntimeOverheadGiB = 1.0;   // CUDA context, activations, CUDA graphs (per GPU)
    private const double UsableFraction = 0.9;       // what engines claim by default (vLLM, SGLang, TRT-LLM)

    /// <summary>Bytes per parameter as the engines load it. 32-bit checkpoints run in 16-bit;
    /// Hugging Face counts AWQ/GPTQ 4-bit weights as unpacked I32 parameters.</summary>
    private static double BytesPerParameter(string dtype) => dtype switch
    {
        "I32" => 0.5,
        "I8" or "U8" or "F8_E4M3" or "F8_E5M2" => 1,
        _ => 2,
    };

    public static double WeightsGiB(ModelSpec m) => m.ParametersByDtype.Sum(p => p.Value * BytesPerParameter(p.Key)) / GiB;

    /// <summary>KV cache for one sequence of maxModelLen tokens, which every engine needs at minimum.</summary>
    public static double KvCacheGiB(ModelSpec m, int maxModelLen) =>
        m is { Layers: { } layers, KvHeads: { } heads, HeadDim: { } dim } ? 2.0 * layers * heads * dim * 2 * maxModelLen / GiB : 0;

    /// <summary>Null if the model fits, otherwise why not.</summary>
    public static string? Check(ModelSpec m, int maxModelLen, int gpuCount, double gpuMemoryGiB)
    {
        var weights = WeightsGiB(m);
        if (weights == 0) return null;   // no safetensors metadata: can't tell
        var kv = KvCacheGiB(m, maxModelLen);
        var need = weights + kv + RuntimeOverheadGiB * gpuCount;
        var usable = gpuMemoryGiB * gpuCount * UsableFraction;
        return need <= usable ? null
            : $"Needs about {need:F1} GiB of GPU memory (weights {weights:F1} + KV cache for {maxModelLen} tokens {kv:F1} " +
              $"+ runtime {RuntimeOverheadGiB * gpuCount:F1}), but {gpuCount} × {gpuMemoryGiB} GiB leaves {usable:F1} GiB. " +
              "Try a smaller or quantized model, a lower Max len, or more GPUs.";
    }
}
