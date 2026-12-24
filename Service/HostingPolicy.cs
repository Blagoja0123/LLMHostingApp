namespace Service;

/// <summary>Business rules for hosting. Defaults can be overridden in the "Hosting" configuration section.</summary>
public class HostingPolicy
{
    /// <summary>GPUs that deployments may hold in total; extra ones queue as Pending. Null = no limit.</summary>
    public int? MaxGpus { get; set; }

    /// <summary>Fail a deployment that makes no progress while provisioning. Waiting for a free GPU doesn't count.</summary>
    public TimeSpan ProvisioningTimeout { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Fail a deployment whose engine runs but doesn't become ready (includes downloading the model).</summary>
    public TimeSpan LoadingTimeout { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How long a failed deployment is kept for inspecting its logs before its GPUs are released.</summary>
    public TimeSpan FailedRetention { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Minimum time a stop or restart takes, so the old Service and route are gone before new ones
    /// with the same names are created.
    /// </summary>
    public TimeSpan TeardownGrace { get; set; } = TimeSpan.FromSeconds(10);
}
