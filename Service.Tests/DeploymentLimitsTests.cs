using Domain;
using Repository;
using Service.Orchestration;

namespace Service.Tests;

public class DeploymentLimitsTests
{
    private sealed class Repo : IDeploymentRepository
    {
        public List<ModelDeployment> Items { get; } = [];
        public Task AddAsync(ModelDeployment d, CancellationToken ct) { Items.Add(d); return Task.CompletedTask; }
        public Task<ModelDeployment?> GetAsync(string id, CancellationToken ct) => Task.FromResult(Items.FirstOrDefault(d => d.Id == id));
        public Task<List<ModelDeployment>> ListAsync(Guid ownerId, CancellationToken ct) =>
            Task.FromResult(Items.Where(d => d.OwnerId == ownerId && d.Status != DeploymentStatus.Deleted).ToList());
        public Task<List<ModelDeployment>> GetActiveAsync(CancellationToken ct) => Task.FromResult(Items.ToList());
        public Task<bool> SaveChangesAsync(CancellationToken ct) => Task.FromResult(true);
    }

    private readonly Repo _repo = new();
    private readonly HostingPolicy _policy = new();
    private readonly FakeCatalog _catalog = new();
    private readonly FakeHfTokenStore _tokens = new();
    private readonly DeploymentService _service;
    private readonly Guid _ana = Guid.NewGuid(), _bob = Guid.NewGuid();

    public DeploymentLimitsTests() => _service = new(_repo, _policy, _catalog, _tokens);

    private Task<CreateDeploymentResult> Create(Guid owner, int gpus = 1, string model = "Qwen/Qwen2.5-0.5B-Instruct", int maxLen = 2048) =>
        _service.CreateAsync(new(model, "vllm", maxLen, 4, gpus), owner, default);

    private static readonly ModelSpec Small = new(new() { ["BF16"] = 500_000_000 }, Layers: 24, KvHeads: 2, HeadDim: 64);
    private static readonly ModelSpec Llama8B = new(new() { ["BF16"] = 8_030_261_248 }, Layers: 32, KvHeads: 8, HeadDim: 128);

    [Fact]
    public async Task Gpu_limit_per_user_counts_everything_but_stopped_deployments()
    {
        _policy.MaxGpusPerUser = 1;
        var first = (await Create(_ana)).Deployment!;

        Assert.Contains("GpuCount", (await Create(_ana)).Errors.Keys);
        Assert.True((await Create(_bob)).IsValid);   // limits are per user

        first.Status = DeploymentStatus.Stopped;
        Assert.True((await Create(_ana)).IsValid);
    }

    [Fact]
    public async Task Starting_a_stopped_deployment_respects_the_gpu_limit()
    {
        _policy.MaxGpusPerUser = 1;
        var stopped = (await Create(_ana)).Deployment!;
        stopped.Status = DeploymentStatus.Stopped;
        await Create(_ana);

        Assert.Equal(ActionResult.OverQuota, await _service.RequestStartAsync(stopped.Id, default));
        Assert.Equal(DeploymentStatus.Stopped, stopped.Status);
    }

    [Fact]
    public async Task Deployments_per_user_are_limited_and_deleted_ones_dont_count()
    {
        _policy.MaxDeploymentsPerUser = 2;
        var first = (await Create(_ana)).Deployment!;
        await Create(_ana);

        Assert.Contains("Quota", (await Create(_ana)).Errors.Keys);
        first.Status = DeploymentStatus.Deleted;
        Assert.True((await Create(_ana)).IsValid);
    }

    [Theory]
    [InlineData(ModelLookupStatus.NotFound, "wasn't found")]
    [InlineData(ModelLookupStatus.NoAccess, "gated")]
    public async Task Missing_or_inaccessible_models_are_rejected(ModelLookupStatus status, string message)
    {
        _catalog.Result = new(status);

        var r = await Create(_ana);

        Assert.Contains(message, r.Errors["Model"][0]);
    }

    [Fact]
    public async Task Model_lookup_uses_the_owners_hf_token()
    {
        await _tokens.SetAsync(_ana, "hf_ana", default);

        await Create(_ana);

        Assert.Equal("hf_ana", _catalog.LastToken);
    }

    [Fact]
    public async Task Too_big_a_model_is_rejected_when_gpu_memory_is_known()
    {
        _catalog.Result = new(ModelLookupStatus.Found, Llama8B);
        Assert.True((await Create(_ana)).IsValid);   // GpuMemoryGiB not configured: no check

        _policy.GpuMemoryGiB = 8;
        var r = await Create(_ana);
        Assert.Contains("GiB", r.Errors["Model"][0]);

        _catalog.Result = new(ModelLookupStatus.Found, Small);
        Assert.True((await Create(_ana)).IsValid);
    }

    [Fact]
    public async Task Unreachable_catalog_doesnt_block_deploying()
    {
        _policy.GpuMemoryGiB = 8;
        _catalog.Result = new(ModelLookupStatus.Unknown);

        Assert.True((await Create(_ana)).IsValid);
    }
}

public class ModelFitTests
{
    [Fact]
    public void Qwen_half_b_fits_an_8_GiB_gpu() =>
        Assert.Null(ModelFit.Check(new(new() { ["BF16"] = 494_032_768 }, 24, 2, 64), 2048, 1, 8));

    [Fact]
    public void Llama_8b_in_bf16_does_not_fit_8_GiB_but_fits_two_24_GiB_gpus()
    {
        var llama = new ModelSpec(new() { ["BF16"] = 8_030_261_248 }, 32, 8, 128);
        Assert.NotNull(ModelFit.Check(llama, 8192, 1, 8));
        Assert.Null(ModelFit.Check(llama, 8192, 2, 24));
    }

    [Fact]
    public void Awq_counts_unpacked_4_bit_weights_as_half_a_byte()
    {
        // Qwen2.5-7B-Instruct-AWQ as the Hub reports it: about 5.4 GiB of weights, not 26 GiB.
        var awq = new ModelSpec(new() { ["I32"] = 6_525_288_448, ["F16"] = 1_090_328_064 }, 28, 4, 128);
        Assert.InRange(ModelFit.WeightsGiB(awq), 5, 5.5);
    }

    [Fact]
    public void Kv_cache_grows_with_context_length()
    {
        var m = new ModelSpec(new() { ["BF16"] = 1 }, Layers: 32, KvHeads: 8, HeadDim: 128);
        Assert.Equal(1.0, ModelFit.KvCacheGiB(m, 8192), 3);   // 128 KiB per token × 8192
        Assert.Equal(0, ModelFit.KvCacheGiB(m with { Layers = null }, 8192));
    }

    [Fact]
    public void Float32_checkpoints_are_loaded_in_16_bit() =>
        Assert.Equal(ModelFit.WeightsGiB(new(new() { ["BF16"] = 1_000_000_000 })),
                     ModelFit.WeightsGiB(new(new() { ["F32"] = 1_000_000_000 })));
}
