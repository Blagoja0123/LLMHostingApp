using Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Repository;
using Service.Orchestration;

namespace Service.Tests;

public class DeploymentLifecycleTests
{
    private sealed class Repo : IDeploymentRepository
    {
        public List<ModelDeployment> Items { get; } = [];
        /// <summary>Simulates another writer winning the next save.</summary>
        public Action? ConflictOnce { get; set; }
        public Task AddAsync(ModelDeployment d, CancellationToken ct) { Items.Add(d); return Task.CompletedTask; }
        public Task<ModelDeployment?> GetAsync(string id, CancellationToken ct) => Task.FromResult(Items.FirstOrDefault(d => d.Id == id));
        public Task<List<ModelDeployment>> ListAsync(Guid ownerId, CancellationToken ct) => Task.FromResult(Items.Where(d => d.OwnerId == ownerId).ToList());
        public Task<List<ModelDeployment>> GetActiveAsync(CancellationToken ct) => Task.FromResult(
            Items.Where(d => d.Status is not (DeploymentStatus.Stopped or DeploymentStatus.Deleted)).ToList());
        public Task<bool> SaveChangesAsync(CancellationToken ct)
        {
            if (ConflictOnce is not { } conflict) return Task.FromResult(true);
            ConflictOnce = null;
            conflict();
            return Task.FromResult(false);
        }
    }

    private sealed class Orchestrator : IInferenceOrchestrator
    {
        public Dictionary<string, RuntimeState> States { get; } = [];
        public HashSet<string> Broken { get; } = [];
        public List<string> Applied { get; } = [];
        public Task ApplyAsync(ModelDeployment d, CancellationToken ct)
        {
            if (Broken.Contains(d.Id)) throw new InvalidOperationException("boom");
            Applied.Add(d.Id);
            States.TryAdd(d.Id, new(RuntimePhase.Starting));
            return Task.CompletedTask;
        }
        public Task<RuntimeState> GetStateAsync(string id, CancellationToken ct) =>
            Task.FromResult(States.GetValueOrDefault(id) ?? new(RuntimePhase.NotFound));
        public Task DeleteAsync(string id, CancellationToken ct) { States.Remove(id); return Task.CompletedTask; }
        public Task<string> GetLogsAsync(string id, int tailLines, CancellationToken ct) => Task.FromResult("");
    }

    private readonly Repo _repo = new();
    private readonly Orchestrator _runtime = new();
    private readonly HostingPolicy _policy = new();
    private readonly DeploymentReconciler _reconciler;
    private readonly DeploymentService _service;

    public DeploymentLifecycleTests()
    {
        _reconciler = new(_runtime, _policy, NullLogger<DeploymentReconciler>.Instance);
        _service = new(_repo, _policy, new FakeCatalog(), new Service.Orchestration.FakeHfTokenStore());
    }

    private ModelDeployment Add(string id, DeploymentStatus status, RuntimeState? state = null, int gpus = 1, TimeSpan age = default)
    {
        var at = DateTimeOffset.UtcNow - age;
        var d = new ModelDeployment { Id = id, Model = "m", GpuCount = gpus, Status = status, StatusReason = state?.Reason,
                                      CreatedAt = at, UpdatedAt = at };
        _repo.Items.Add(d);
        if (state is not null) _runtime.States[id] = state;
        return d;
    }

    private Task Pass() => _reconciler.ReconcileAllAsync(_repo, CancellationToken.None);

    [Fact]
    public async Task Ready_deployment_that_crashes_becomes_failed()
    {
        var d = Add("a", DeploymentStatus.Ready, new(RuntimePhase.Failed, "CrashLoopBackOff"));
        await Pass();
        Assert.Equal((DeploymentStatus.Failed, "CrashLoopBackOff"), (d.Status, d.StatusReason));
    }

    [Fact]
    public async Task Ready_deployment_whose_objects_vanish_is_recreated()
    {
        var d = Add("a", DeploymentStatus.Ready);
        await Pass();
        Assert.Equal(DeploymentStatus.Provisioning, d.Status);
        Assert.Contains("a", _runtime.States.Keys);
    }

    [Fact]
    public async Task Running_deployment_is_applied_again_once_per_run()
    {
        var d = Add("a", DeploymentStatus.Ready, new(RuntimePhase.Ready));
        await Pass();
        await Pass();
        Assert.Equal(1, _runtime.Applied.Count(id => id == "a"));
        Assert.Equal(DeploymentStatus.Ready, d.Status);
    }

    [Fact]
    public async Task Loading_without_progress_times_out()
    {
        var stuck = Add("a", DeploymentStatus.Loading, new(RuntimePhase.Starting), age: TimeSpan.FromHours(2));
        var recent = Add("b", DeploymentStatus.Loading, new(RuntimePhase.Starting), age: TimeSpan.FromMinutes(5));
        await Pass();
        Assert.Equal(DeploymentStatus.Failed, stuck.Status);
        Assert.StartsWith("Timed out", stuck.StatusReason);
        Assert.Equal(DeploymentStatus.Loading, recent.Status);
    }

    [Fact]
    public async Task Waiting_for_a_gpu_never_times_out()
    {
        var d = Add("a", DeploymentStatus.Provisioning, new(RuntimePhase.Starting, "Unschedulable: Insufficient nvidia.com/gpu"),
                    age: TimeSpan.FromDays(1));
        await Pass();
        Assert.Equal(DeploymentStatus.Provisioning, d.Status);
    }

    [Fact]
    public async Task Failed_deployment_keeps_its_pod_for_a_while_then_releases_it()
    {
        var old = Add("a", DeploymentStatus.Failed, new(RuntimePhase.Failed, "x"), age: TimeSpan.FromHours(1));
        Add("b", DeploymentStatus.Failed, new(RuntimePhase.Failed, "x"));
        await Pass();
        Assert.Equal(["b"], _runtime.States.Keys);
        Assert.Equal((DeploymentStatus.Failed, "x"), (old.Status, old.StatusReason));
    }

    [Fact]
    public async Task Gpu_limit_queues_in_order_and_does_not_block_cpu_deployments()
    {
        _policy.MaxGpus = 4;
        var running = Add("run", DeploymentStatus.Ready, new(RuntimePhase.Ready), gpus: 2);
        var big = Add("big", DeploymentStatus.Pending, gpus: 4, age: TimeSpan.FromMinutes(2));
        var small = Add("small", DeploymentStatus.Pending, gpus: 1, age: TimeSpan.FromMinutes(1));
        var sim = Add("sim", DeploymentStatus.Pending, gpus: 0);
        await Pass();
        Assert.Equal(DeploymentStatus.Pending, big.Status);
        Assert.StartsWith("Queued", big.StatusReason);
        Assert.Equal(DeploymentStatus.Pending, small.Status);
        Assert.Equal(DeploymentStatus.Provisioning, sim.Status);

        running.SetStatus(DeploymentStatus.Deleting);
        await Pass();
        Assert.Equal(DeploymentStatus.Provisioning, big.Status);
        Assert.Equal(DeploymentStatus.Pending, small.Status);
    }

    [Fact]
    public async Task Without_a_gpu_limit_everything_is_applied()
    {
        var d = Add("a", DeploymentStatus.Pending, gpus: 8);
        await Pass();
        Assert.Equal(DeploymentStatus.Provisioning, d.Status);
    }

    [Fact]
    public async Task One_broken_deployment_does_not_hold_up_the_others()
    {
        var broken = Add("a", DeploymentStatus.Pending, age: TimeSpan.FromMinutes(1));
        var fine = Add("b", DeploymentStatus.Pending);
        _runtime.Broken.Add("a");
        await Pass();
        Assert.Equal(DeploymentStatus.Pending, broken.Status);
        Assert.Equal(DeploymentStatus.Provisioning, fine.Status);
    }

    [Fact]
    public async Task Stop_releases_the_runtime_and_start_brings_it_back()
    {
        _policy.TeardownGrace = TimeSpan.Zero;
        var d = Add("a", DeploymentStatus.Ready, new(RuntimePhase.Ready));
        Assert.Equal(ActionResult.Accepted, await _service.RequestStopAsync("a", default));
        Assert.Equal(ActionResult.Conflict, await _service.RequestStartAsync("a", default));
        await Pass();
        Assert.Equal(DeploymentStatus.Stopped, d.Status);
        Assert.Empty(_runtime.States);

        Assert.Equal(ActionResult.Accepted, await _service.RequestStartAsync("a", default));
        await Pass();
        Assert.Equal(DeploymentStatus.Provisioning, d.Status);
    }

    [Fact]
    public async Task Retrying_a_failed_deployment_replaces_the_failed_runtime()
    {
        var d = Add("a", DeploymentStatus.Failed, new(RuntimePhase.Failed, "x"));
        await _service.RequestStartAsync("a", default);
        await Pass();
        Assert.Equal(DeploymentStatus.Restarting, d.Status);   // torn down, grace period still running
        Assert.Empty(_runtime.States);

        _policy.TeardownGrace = TimeSpan.Zero;
        await Pass();
        await Pass();
        Assert.Equal(DeploymentStatus.Provisioning, d.Status);
        Assert.Equal(RuntimePhase.Starting, _runtime.States["a"].Phase);
    }

    [Fact]
    public async Task Delete_is_retried_when_the_reconciler_saves_first()
    {
        var d = Add("a", DeploymentStatus.Loading, new(RuntimePhase.Starting));
        _repo.ConflictOnce = () => d.Status = DeploymentStatus.Ready;
        Assert.True(await _service.RequestDeleteAsync("a", default));
        Assert.Equal(DeploymentStatus.Deleting, d.Status);
    }

    [Fact]
    public async Task Actions_on_missing_or_deleted_deployments_are_not_found()
    {
        Add("gone", DeploymentStatus.Deleted);
        Assert.Equal(ActionResult.NotFound, await _service.RequestStartAsync("nope", default));
        Assert.Equal(ActionResult.NotFound, await _service.RequestStopAsync("gone", default));
        Assert.False(await _service.RequestDeleteAsync("gone", default));
    }

    [Theory]
    [InlineData("gpt2", true)] [InlineData("Qwen/Qwen2.5-0.5B-Instruct", true)]
    [InlineData("--trust-remote-code", false)] [InlineData("a/b/c", false)] [InlineData("has space", false)]
    public async Task Model_must_look_like_a_hugging_face_id(string model, bool valid) =>
        Assert.Equal(valid, (await _service.CreateAsync(new(model, "vllm", 2048, 4, 1), Guid.NewGuid(), default)).IsValid);

    [Fact]
    public async Task Requests_larger_than_the_gpu_limit_are_rejected()
    {
        _policy.MaxGpus = 2;
        Assert.False((await _service.CreateAsync(new("gpt2", "vllm", 2048, 4, 4), Guid.NewGuid(), default)).IsValid);
    }

    [Fact]
    public void Status_reason_is_cut_to_what_the_database_accepts()
    {
        var d = new ModelDeployment();
        d.SetStatus(DeploymentStatus.Failed, new string('x', 5000));
        Assert.Equal(ModelDeployment.MaxStatusReasonLength, d.StatusReason!.Length);
    }
}
