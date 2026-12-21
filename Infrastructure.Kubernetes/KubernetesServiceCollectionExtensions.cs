using Infrastructure.Kubernetes.Adapters;
using k8s;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Service.Orchestration;

namespace Infrastructure.Kubernetes;

public static class KubernetesServiceCollectionExtensions
{
    public static IServiceCollection AddKubernetesOrchestration(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<KubernetesOptions>(config.GetSection(KubernetesOptions.Section));
        // ~/.kube/config locally, the pod's service account when running in-cluster.
        services.AddSingleton<IKubernetes>(_ => new k8s.Kubernetes(KubernetesClientConfiguration.BuildDefaultConfig()));
        services.AddSingleton<IEngineAdapter, VllmAdapter>();
        services.AddSingleton<IEngineAdapter, SglangAdapter>();
        services.AddSingleton<IEngineAdapter, TrtllmAdapter>();
        services.AddSingleton<IEngineAdapter, SimulatorAdapter>();
        services.AddSingleton<IInferenceOrchestrator, KubernetesOrchestrator>();
        return services;
    }
}
