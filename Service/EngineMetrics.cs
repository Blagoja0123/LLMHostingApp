using System.Globalization;

namespace Service;

/// <summary>The few numbers worth showing for an engine, read from its Prometheus /metrics. Null = engine doesn't report it.</summary>
public record EngineMetrics(
    double? RequestsRunning, double? RequestsWaiting, double? KvCacheUsage,   // KvCacheUsage: 0..1
    double? PromptTokens, double? GenerationTokens, double? RequestsFinished,  // totals since the engine started
    double? AvgTimeToFirstTokenSeconds, double? AvgLatencySeconds)
{
    /// <summary>Where the engine serves Prometheus text. TRT-LLM's /metrics is JSON iteration stats instead.</summary>
    public static string PathFor(string backend) => backend == "trtllm" ? "/prometheus/metrics" : "/metrics";

    // Each engine names the same thing differently: the first name present wins.
    // TRT-LLM doesn't report running or waiting requests.
    public static EngineMetrics FromPrometheus(string text)
    {
        var m = Parse(text);
        double? First(params string[] names) =>
            names.Where(m.ContainsKey).Select(n => (double?)m[n].Sum).FirstOrDefault();
        // A usage gauge is reported once per GPU (tensor-parallel rank): average it rather than add it up.
        double? Mean(params string[] names) =>
            names.Where(m.ContainsKey).Select(n => (double?)(m[n].Sum / m[n].Samples)).FirstOrDefault();
        double? Average(params string[] histograms) => histograms
            .Where(h => m.ContainsKey($"{h}_sum") && m.GetValueOrDefault($"{h}_count").Sum > 0)
            .Select(h => (double?)(m[$"{h}_sum"].Sum / m[$"{h}_count"].Sum)).FirstOrDefault();

        return new(
            First("vllm:num_requests_running", "sglang:num_running_reqs"),
            First("vllm:num_requests_waiting", "sglang:num_queue_reqs"),
            Mean("vllm:kv_cache_usage_perc", "vllm:gpu_cache_usage_perc", "sglang:token_usage", "trtllm_kv_cache_utilization"),
            First("vllm:prompt_tokens_total", "sglang:prompt_tokens_total", "trtllm_prompt_tokens_total"),
            First("vllm:generation_tokens_total", "sglang:generation_tokens_total", "trtllm_generation_tokens_total"),
            First("vllm:request_success_total", "sglang:num_requests_total", "trtllm_request_success_total"),
            Average("vllm:time_to_first_token_seconds", "sglang:time_to_first_token_seconds", "trtllm_time_to_first_token_seconds"),
            Average("vllm:e2e_request_latency_seconds", "sglang:e2e_request_latency_seconds", "trtllm_e2e_request_latency_seconds"));
    }

    /// <summary>Metric name → its values summed over label sets (e.g. request_success_total per finish reason),
    /// and how many label sets there were.</summary>
    public static Dictionary<string, (double Sum, int Samples)> Parse(string text)
    {
        var values = new Dictionary<string, (double Sum, int Samples)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var nameEnd = line.IndexOfAny(['{', ' ']);
            if (nameEnd <= 0) continue;
            var rest = line[nameEnd] == '{' ? line[(line.LastIndexOf('}') + 1)..] : line[nameEnd..];
            var number = rest.Trim().Split(' ')[0];
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v)) continue;
            var (sum, samples) = values.GetValueOrDefault(line[..nameEnd]);
            values[line[..nameEnd]] = (sum + v, samples + 1);
        }
        return values;
    }
}
