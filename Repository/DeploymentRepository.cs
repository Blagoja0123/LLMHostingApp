using Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Repository;

public interface IDeploymentRepository
{
    Task AddAsync(ModelDeployment d, CancellationToken ct);
    Task<ModelDeployment?> GetAsync(string id, CancellationToken ct);
    Task<List<ModelDeployment>> ListAsync(CancellationToken ct);
    /// <summary>Deployments the reconciler looks after: all except Stopped and Deleted.</summary>
    Task<List<ModelDeployment>> GetActiveAsync(CancellationToken ct);
    /// <summary>False if someone else changed the deployment first; it then holds the current database values.</summary>
    Task<bool> SaveChangesAsync(CancellationToken ct);
}

public class DeploymentRepository(DeploymentsDbContext db) : IDeploymentRepository
{
    private static readonly DeploymentStatus[] Inactive = [DeploymentStatus.Stopped, DeploymentStatus.Deleted];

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
        db.Deployments.Where(d => !Inactive.Contains(d.Status)).ToListAsync(ct);

    public async Task<bool> SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException e)
        {
            foreach (var entry in e.Entries) await entry.ReloadAsync(ct);
            return false;
        }
    }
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
