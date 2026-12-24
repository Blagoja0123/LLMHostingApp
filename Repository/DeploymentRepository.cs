using Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Repository;

public interface IDeploymentRepository
{
    Task AddAsync(ModelDeployment d, CancellationToken ct);
    Task<ModelDeployment?> GetAsync(string id, CancellationToken ct);
    Task<List<ModelDeployment>> ListAsync(Guid ownerId, CancellationToken ct);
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

    public Task<List<ModelDeployment>> ListAsync(Guid ownerId, CancellationToken ct) =>
        db.Deployments.Where(d => d.OwnerId == ownerId && d.Status != DeploymentStatus.Deleted)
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

public interface IUserRepository
{
    Task<User?> GetByEmailAsync(string email, CancellationToken ct);
    /// <summary>False if the email is already taken.</summary>
    Task<bool> AddAsync(User user, CancellationToken ct);
}

public class UserRepository(DeploymentsDbContext db) : IUserRepository
{
    public Task<User?> GetByEmailAsync(string email, CancellationToken ct) =>
        db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

    public async Task<bool> AddAsync(User user, CancellationToken ct)
    {
        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)   // unique index on Email: a concurrent sign-up won
        {
            db.Users.Entry(user).State = EntityState.Detached;
            return false;
        }
    }
}

public interface IApiKeyRepository
{
    Task AddAsync(ApiKey key, CancellationToken ct);
    Task<ApiKey?> GetAsync(Guid id, CancellationToken ct);
    Task<List<ApiKey>> ListAsync(Guid userId, CancellationToken ct);
    Task DeleteAsync(ApiKey key, CancellationToken ct);
}

public class ApiKeyRepository(DeploymentsDbContext db) : IApiKeyRepository
{
    public async Task AddAsync(ApiKey key, CancellationToken ct)
    {
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(ct);
    }

    public Task<ApiKey?> GetAsync(Guid id, CancellationToken ct) => db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct);

    public Task<List<ApiKey>> ListAsync(Guid userId, CancellationToken ct) =>
        db.ApiKeys.Where(k => k.UserId == userId).OrderBy(k => k.CreatedAt).ToListAsync(ct);

    public async Task DeleteAsync(ApiKey key, CancellationToken ct)
    {
        db.ApiKeys.Remove(key);
        await db.SaveChangesAsync(ct);
    }
}

public static class RepositoryServiceCollectionExtensions
{
    public static IServiceCollection AddRepository(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<DeploymentsDbContext>(o => o.UseNpgsql(connectionString));
        services.AddScoped<IDeploymentRepository, DeploymentRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IApiKeyRepository, ApiKeyRepository>();
        return services;
    }
}
