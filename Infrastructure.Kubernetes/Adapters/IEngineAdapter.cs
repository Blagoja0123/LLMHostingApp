using Domain;

namespace Infrastructure.Kubernetes.Adapters;

public interface IEngineAdapter
{
    string Backend { get; }
    (string Image, List<string> Args) BuildContainer(ModelDeployment d);
}