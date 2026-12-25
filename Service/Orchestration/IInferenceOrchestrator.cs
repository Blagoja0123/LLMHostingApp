using Domain;

namespace Service.Orchestration;

public interface IInferenceOrchestrator
{
    Task ApplyAsync(ModelDeployment d, CancellationToken ct);      // idempotent create/update
    Task<RuntimeState> GetStateAsync(string id, CancellationToken ct);
    Task DeleteAsync(string id, CancellationToken ct);             // idempotent; NotFound is success
    /// <summary>The engine's last lines of output; empty if it hasn't started.</summary>
    Task<string> GetLogsAsync(string id, int tailLines, CancellationToken ct);
}

public record RuntimeState(RuntimePhase Phase, string? Reason = null);

/// <summary>
/// Starting = objects exist but the engine isn't serving yet. Reason is the container's waiting
/// reason (e.g. ContainerCreating) while it isn't running, and null once the process is up and loading.
/// </summary>
public enum RuntimePhase { NotFound, Starting, Ready, Failed }
