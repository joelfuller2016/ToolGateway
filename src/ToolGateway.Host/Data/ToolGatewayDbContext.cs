using Microsoft.EntityFrameworkCore;

namespace ToolGateway.Host.Data;

/// <summary>
/// EF Core database context for ToolGateway's SQLite persistence layer.
/// Manages proxy API settings and general application settings.
/// </summary>
public sealed class ToolGatewayDbContext : DbContext
{
    public ToolGatewayDbContext(DbContextOptions<ToolGatewayDbContext> options) : base(options) { }

    public DbSet<ProxyApiSettingEntity> ProxyApiSettings => Set<ProxyApiSettingEntity>();
    public DbSet<AppSettingEntity> AppSettings => Set<AppSettingEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProxyApiSettingEntity>(e =>
        {
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<AppSettingEntity>(e =>
        {
            e.HasKey(x => x.Key);
        });
    }
}
