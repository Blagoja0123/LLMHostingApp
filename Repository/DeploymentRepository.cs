using Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Repository;

public interface IDeploymentRepository
{
    Task AddAsync(ModelDeployment d, CancellationToken ct);
    Task<ModelDeployment?> GetAsync(string id, CancellationToken ct);
    Task<List<ModelDeployment>> ListAsync(CancellationToken ct);
    /// <summary>Deployments the reconciler still has work to do on.</summary>
    Task<List<ModelDeployment>> GetActiveAsync(CancellationToken ct);
    Task SaveChangesAsync(CancellationToken ct);
}

public class DeploymentRepository(DeploymentsDbContext db) : IDeploymentRepository
{
    private static readonly DeploymentStatus[] Active =
        [DeploymentStatus.Pending, DeploymentStatus.Provisioning, DeploymentStatus.Loading, DeploymentStatus.Deleting];

    public async Task AddAsync(ModelDeployment d, CancellationToken ct)
    {
        db.Deployments.Add(d);
        await db.SaveChangesAsync(ct);
    }

    public Task<ModelDeployment?> GetAsync(string id, CancellationToken ct) =>
        db.Deployments.FirstOrDefaultAsync(d => d.Id == id, ct);

    public Task<List<ModelDeployment>> ListAsync(CancellationToken ct) =>
        db.Deployments.Where(d => d.Status != DeploymentStatus.Deleted)
                      .OrderByDescending(d => d.CreatedAt).ToListAsync(ct);

    public Task<List<ModelDeployment>> GetActiveAsync(CancellationToken ct) =>
        db.Deployments.Where(d => Active.Contains(d.Status)).ToListAsync(ct);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}

public static class RepositoryServiceCollectionExtensions
{
    public static IServiceCollection AddRepository(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<DeploymentsDbContext>(o => o.UseNpgsql(connectionString));
        services.AddScoped<IDeploymentRepository, DeploymentRepository>();
        return services;
    }
}
