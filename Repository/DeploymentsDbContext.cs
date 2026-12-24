using Domain;
using Microsoft.EntityFrameworkCore;

namespace Repository;

public class DeploymentsDbContext(DbContextOptions<DeploymentsDbContext> options) : DbContext(options)
{
    public DbSet<ModelDeployment> Deployments => Set<ModelDeployment>();
    public DbSet<User> Users => Set<User>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ModelDeployment>(e =>
        {
            e.ToTable("deployments");
            e.HasKey(d => d.Id);
            e.Property(d => d.Id).HasMaxLength(16);
            e.Property(d => d.Model).HasMaxLength(256).IsRequired();
            e.Property(d => d.Backend).HasMaxLength(16).IsRequired();
            e.Property(d => d.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(d => d.StatusReason).HasMaxLength(ModelDeployment.MaxStatusReasonLength);
            // Every status change moves UpdatedAt, so concurrent changes (user vs. reconciler) are detected.
            e.Property(d => d.UpdatedAt).IsConcurrencyToken();
            e.Ignore(d => d.EndpointPath);
            e.HasIndex(d => d.Status);
            e.HasIndex(d => d.OwnerId);
            e.HasOne<User>().WithMany().HasForeignKey(d => d.OwnerId);
        });

        b.Entity<User>(e =>
        {
            e.ToTable("users");
            e.Property(u => u.Email).HasMaxLength(256).IsRequired();
            e.Property(u => u.PasswordHash).HasMaxLength(256).IsRequired();
            e.HasIndex(u => u.Email).IsUnique();
        });

        b.Entity<ApiKey>(e =>
        {
            e.ToTable("api_keys");
            e.Property(k => k.Name).HasMaxLength(64).IsRequired();
            e.Property(k => k.Prefix).HasMaxLength(16).IsRequired();
            e.HasIndex(k => k.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(k => k.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
