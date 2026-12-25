using Domain;
using Repository;

namespace Service.Tests;

public class DeploymentValidationTests
{
    private sealed class InMemoryRepo : IDeploymentRepository
    {
        public List<ModelDeployment> Items { get; } = [];
        public Task AddAsync(ModelDeployment d, CancellationToken ct) { Items.Add(d); return Task.CompletedTask; }
        public Task<ModelDeployment?> GetAsync(string id, CancellationToken ct) => Task.FromResult(Items.FirstOrDefault(d => d.Id == id));
        public Task<List<ModelDeployment>> ListAsync(Guid ownerId, CancellationToken ct) => Task.FromResult(Items.Where(d => d.OwnerId == ownerId).ToList());
        public Task<List<ModelDeployment>> GetActiveAsync(CancellationToken ct) => Task.FromResult(Items.ToList());
        public Task<bool> SaveChangesAsync(CancellationToken ct) => Task.FromResult(true);
    }

    private static Task<CreateDeploymentResult> Create(string backend, int gpus) =>
        new DeploymentService(new InMemoryRepo(), new HostingPolicy(), new FakeCatalog(), new Service.Orchestration.FakeHfTokenStore()).CreateAsync(
            new("Qwen/Qwen2.5-0.5B-Instruct", backend, 2048, 4, gpus), Guid.NewGuid(), CancellationToken.None);

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(4)] [InlineData(8)]
    public async Task Trtllm_accepts_power_of_two_gpu_counts(int gpus)
    {
        var r = await Create("trtllm", gpus);

        Assert.True(r.IsValid);
        Assert.Equal("trtllm", r.Deployment!.Backend);
    }

    [Theory]
    [InlineData(0)] [InlineData(3)] [InlineData(16)]
    public async Task Trtllm_rejects_invalid_gpu_counts(int gpus)
    {
        var r = await Create("trtllm", gpus);

        Assert.False(r.IsValid);
        Assert.Contains("GpuCount", r.Errors.Keys);
    }

    [Fact]
    public async Task Sim_still_requires_zero_gpus()
    {
        Assert.True((await Create("sim", 0)).IsValid);
        Assert.False((await Create("sim", 1)).IsValid);
    }

    [Fact]
    public async Task Unknown_backend_is_rejected_and_lists_trtllm()
    {
        var r = await Create("tensorrt", 1);

        Assert.False(r.IsValid);
        Assert.Contains("trtllm", r.Errors["Backend"][0]);
    }
}
