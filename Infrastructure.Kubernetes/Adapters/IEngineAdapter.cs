using Domain;

namespace Infrastructure.Kubernetes.Adapters;

/// <summary>How to run one inference engine: always passed to the image's ENTRYPOINT as args, serving on port 8000.</summary>
public record EngineContainer(
    string Image,
    List<string> Args,
    string ReadinessPath = "/v1/models",
    bool RequiresGpu = false);

public interface IEngineAdapter
{
    string Backend { get; }
    EngineContainer BuildContainer(ModelDeployment d);
}
