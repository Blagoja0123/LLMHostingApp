namespace Service.Tests;

/// <summary>Samples are trimmed from each engine's real /metrics output (vLLM 0.35, SGLang 0.5.19, TRT-LLM 1.3.0).</summary>
public class EngineMetricsTests
{
    private const string Vllm = """
        # HELP vllm:num_requests_running Number of requests in model execution batches.
        # TYPE vllm:num_requests_running gauge
        vllm:num_requests_running{engine="0",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 1.0
        vllm:num_requests_waiting{engine="0",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 2.0
        vllm:kv_cache_usage_perc{engine="0",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 0.25
        vllm:prompt_tokens_total{engine="0",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 30.0
        vllm:generation_tokens_total{engine="0",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 20.0
        vllm:request_success_total{engine="0",finished_reason="stop",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 2.0
        vllm:request_success_total{engine="0",finished_reason="length",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 1.0
        vllm:time_to_first_token_seconds_count{engine="0",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 2.0
        vllm:time_to_first_token_seconds_sum{engine="0",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 0.1
        vllm:e2e_request_latency_seconds_count{engine="0",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 2.0
        vllm:e2e_request_latency_seconds_sum{engine="0",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 0.5
        """;

    private const string Sglang = """
        sglang:prompt_tokens_total{engine_type="unified",is_streaming="false",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 36.0
        sglang:generation_tokens_total{engine_type="unified",is_streaming="false",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 18.0
        sglang:num_requests_total{engine_type="unified",is_streaming="false",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 2.0
        sglang:num_running_reqs{engine_type="unified",model_name="Qwen/Qwen2.5-0.5B-Instruct",tp_rank="0"} 1.0
        sglang:num_queue_reqs{engine_type="unified",model_name="Qwen/Qwen2.5-0.5B-Instruct",tp_rank="0"} 0.0
        sglang:token_usage{engine_type="unified",model_name="Qwen/Qwen2.5-0.5B-Instruct",tp_rank="0"} 0.2
        sglang:token_usage{engine_type="unified",model_name="Qwen/Qwen2.5-0.5B-Instruct",tp_rank="1"} 0.4
        sglang:time_to_first_token_seconds_sum{engine_type="unified",is_streaming="false",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 6.8
        sglang:time_to_first_token_seconds_count{engine_type="unified",is_streaming="false",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 2.0
        """;

    private const string Trtllm = """
        trtllm_request_success_total{engine_type="pytorch",finished_reason="length",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 2.0
        trtllm_request_success_total{engine_type="pytorch",finished_reason="stop",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 1.0
        trtllm_prompt_tokens_total{engine_type="pytorch",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 90.0
        trtllm_generation_tokens_total{engine_type="pytorch",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 50.0
        trtllm_e2e_request_latency_seconds_sum{engine_type="pytorch",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 0.3
        trtllm_e2e_request_latency_seconds_count{engine_type="pytorch",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 3.0
        trtllm_time_to_first_token_seconds_sum{engine_type="pytorch",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 0.06
        trtllm_time_to_first_token_seconds_count{engine_type="pytorch",model_name="Qwen/Qwen2.5-0.5B-Instruct"} 3.0
        """;

    [Fact]
    public void Vllm_metrics_are_read_and_finish_reasons_added_up()
    {
        var m = EngineMetrics.FromPrometheus(Vllm);

        Assert.Equal(new EngineMetrics(1, 2, 0.25, 30, 20, 3, 0.05, 0.25), m);
    }

    [Fact]
    public void Sglang_metrics_are_read_and_kv_usage_averaged_over_gpus()
    {
        var m = EngineMetrics.FromPrometheus(Sglang);

        Assert.Equal(1, m.RequestsRunning);
        Assert.Equal(0.3, m.KvCacheUsage!.Value, 6);
        Assert.Equal(2, m.RequestsFinished);
        Assert.Equal(3.4, m.AvgTimeToFirstTokenSeconds!.Value, 6);
        Assert.Null(m.AvgLatencySeconds);
    }

    [Fact]
    public void Trtllm_metrics_are_read_and_missing_ones_stay_null()
    {
        var m = EngineMetrics.FromPrometheus(Trtllm);

        Assert.Equal(new EngineMetrics(null, null, null, 90, 50, 3, 0.02, 0.1), m with {
            AvgTimeToFirstTokenSeconds = Math.Round(m.AvgTimeToFirstTokenSeconds!.Value, 6),
            AvgLatencySeconds = Math.Round(m.AvgLatencySeconds!.Value, 6) });
    }

    [Fact]
    public void Histogram_with_no_requests_yet_has_no_average() =>
        Assert.Null(EngineMetrics.FromPrometheus("vllm:e2e_request_latency_seconds_sum 0\nvllm:e2e_request_latency_seconds_count 0").AvgLatencySeconds);

    [Fact]
    public void Garbage_and_comments_are_ignored() =>
        Assert.Equal(new EngineMetrics(null, null, null, null, null, null, null, null),
                     EngineMetrics.FromPrometheus("# just a comment\nnot a metric line\n{}\nfoo{a=\"b\"} NaN\n"));

    [Theory]
    [InlineData("trtllm", "/prometheus/metrics")]
    [InlineData("vllm", "/metrics")]
    [InlineData("sglang", "/metrics")]
    public void Metrics_path_depends_on_the_engine(string backend, string path) =>
        Assert.Equal(path, EngineMetrics.PathFor(backend));
}
