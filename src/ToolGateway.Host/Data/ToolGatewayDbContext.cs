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

    // SelfImprover plugin entities
    public DbSet<ProcessLogEntity> ProcessLogs => Set<ProcessLogEntity>();
    public DbSet<ReflectionEntity> Reflections => Set<ReflectionEntity>();
    public DbSet<SkillEntity> Skills => Set<SkillEntity>();
    public DbSet<PromptVersionEntity> PromptVersions => Set<PromptVersionEntity>();
    public DbSet<ImprovementPlanEntity> ImprovementPlans => Set<ImprovementPlanEntity>();
    public DbSet<ResearchResultEntity> ResearchResults => Set<ResearchResultEntity>();
    public DbSet<MemoryEntryEntity> MemoryEntries => Set<MemoryEntryEntity>();

    // Local Apps
    public DbSet<LocalAppEntity> LocalApps => Set<LocalAppEntity>();
    public DbSet<AppComponentEntity> AppComponents => Set<AppComponentEntity>();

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

        // ProcessLogs: individual indexes on Timestamp, Operation, AppName
        modelBuilder.Entity<ProcessLogEntity>(e =>
        {
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.Operation);
            e.HasIndex(x => x.AppName);
        });

        // Reflections: composite index on AppName + TaskType
        modelBuilder.Entity<ReflectionEntity>(e =>
        {
            e.HasIndex(x => new { x.AppName, x.TaskType });
        });

        // Skills: composite index on AppName + TaskType, plus index on SkillName
        modelBuilder.Entity<SkillEntity>(e =>
        {
            e.HasIndex(x => new { x.AppName, x.TaskType });
            e.HasIndex(x => x.SkillName);
        });

        // PromptVersions: composite index on AppName + TaskType, plus descending index on Score
        modelBuilder.Entity<PromptVersionEntity>(e =>
        {
            e.HasIndex(x => new { x.AppName, x.TaskType });
            e.HasIndex(x => x.Score).IsDescending();
        });

        // ImprovementPlans: indexes on Status and Priority
        modelBuilder.Entity<ImprovementPlanEntity>(e =>
        {
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.Priority);
        });

        // ResearchResults: indexes on Query and Source
        modelBuilder.Entity<ResearchResultEntity>(e =>
        {
            e.HasIndex(x => x.Query);
            e.HasIndex(x => x.Source);
        });

        // MemoryEntries: composite index on Category + Key
        modelBuilder.Entity<MemoryEntryEntity>(e =>
        {
            e.HasIndex(x => new { x.Category, x.Key });
        });

        // LocalApps: unique index on LocalPath, index on Name
        modelBuilder.Entity<LocalAppEntity>(e =>
        {
            e.HasIndex(x => x.LocalPath).IsUnique();
            e.HasIndex(x => x.Name);
        });

        // AppComponents: index on LocalAppId + Order
        modelBuilder.Entity<AppComponentEntity>(e =>
        {
            e.HasIndex(x => x.LocalAppId);
        });
    }
}
