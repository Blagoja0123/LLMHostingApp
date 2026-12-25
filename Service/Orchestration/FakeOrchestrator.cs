using System.Collections.Concurrent;
using Domain;

namespace Service.Orchestration;

/// <summary>In-memory orchestrator for running the state machine without a cluster. Ready ~10 s after Apply.</summary>
public class FakeOrchestrator : IInferenceOrchestrator
{
    private static readonly TimeSpan PullTime = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ReadyTime = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _applied = new();

    public Task ApplyAsync(ModelDeployment d, CancellationToken ct)
    {
        _applied.TryAdd(d.Id, DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    public Task<RuntimeState> GetStateAsync(string id, CancellationToken ct)
    {
        if (!_applied.TryGetValue(id, out var at)) return Task.FromResult(new RuntimeState(RuntimePhase.NotFound));
        var age = DateTimeOffset.UtcNow - at;
        return Task.FromResult(
            age >= ReadyTime ? new RuntimeState(RuntimePhase.Ready)
            : age >= PullTime ? new RuntimeState(RuntimePhase.Starting)
            : new RuntimeState(RuntimePhase.Starting, "ContainerCreating"));
    }

    public Task<string> GetLogsAsync(string id, int tailLines, CancellationToken ct) =>
        Task.FromResult(_applied.TryGetValue(id, out var at)
            ? $"{at:O} fake engine for {id} starting\nfake engine ready, serving on :8000\n" : "");

    public Task DeleteAsync(string id, CancellationToken ct)
    {
        _applied.TryRemove(id, out _);
        return Task.CompletedTask;
    }
}
