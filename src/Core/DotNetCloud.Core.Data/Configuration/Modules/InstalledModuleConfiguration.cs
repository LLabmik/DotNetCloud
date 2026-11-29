using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using DotNetCloud.Core.Data.Entities.Modules;

namespace DotNetCloud.Core.Data.Configuration.Modules;

/// <summary>
/// EF Core configuration for the InstalledModule entity.
/// </summary>
public class InstalledModuleConfiguration : IEntityTypeConfiguration<InstalledModule>
{
    /// <summary>
    /// Configures the InstalledModule entity mapping, constraints, and indexes.
    /// </summary>
    public void Configure(EntityTypeBuilder<InstalledModule> builder)
    {
        // Table naming will be handled by ITableNamingStrategy
        // PostgreSQL: core.installed_modules
        // SQL Server: [core].[InstalledModules]

        // Primary Key (ModuleId is the natural key, not auto-generated)
        builder.HasKey(m => m.ModuleId);

        // Properties
        builder.Property(m => m.ModuleId)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(m => m.Version)
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(m => m.Status)
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(m => m.InstalledAt)
            .IsRequired()
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.Property(m => m.IsRequired)
            .IsRequired()
            .HasDefaultValue(false);

        builder.Property(m => m.UpdatedAt)
            .IsRequired()
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        // Sandbox metadata. The trust tier is provenance-derived and persisted; the data-store
        // mode and sandbox state drive provisioning and operator visibility.
        builder.Property(m => m.TrustTier)
            .IsRequired()
            .HasMaxLength(20)
            .HasConversion<string>()
            // The CLR default for this enum is Required, not Bundled, so EF warned that the database
            // default would silently win for any insert that left the property alone. Naming Bundled
            // as the sentinel makes "unset" mean exactly that and still lets Required be written.
            .HasSentinel(ModuleTrustTier.Bundled)
            .HasDefaultValue(ModuleTrustTier.Bundled);

        builder.Property(m => m.PublisherId)
            .IsRequired(false)
            .HasMaxLength(200);

        builder.Property(m => m.SignedByKeyId)
            .IsRequired(false)
            .HasMaxLength(100);

        builder.Property(m => m.DataStoreMode)
            .IsRequired()
            .HasMaxLength(20)
            .HasConversion<string>()
            .HasDefaultValue(ModuleDataStoreMode.None);

        builder.Property(m => m.SandboxStatus)
            .IsRequired()
            .HasMaxLength(30)
            .HasConversion<string>()
            .HasDefaultValue(ModuleSandboxStatus.Active);

        // Indexes for efficient querying
        builder.HasIndex(m => m.Status)
            .HasDatabaseName("ix_installed_modules_status");

        builder.HasIndex(m => m.TrustTier)
            .HasDatabaseName("ix_installed_modules_trust_tier");

        builder.HasIndex(m => m.SandboxStatus)
            .HasDatabaseName("ix_installed_modules_sandbox_status");

        builder.HasIndex(m => m.InstalledAt)
            .HasDatabaseName("ix_installed_modules_installed_at");

        // Relationships
        builder.HasMany(m => m.CapabilityGrants)
            .WithOne(g => g.Module)
            .HasForeignKey(g => g.ModuleId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_module_capability_grants_module_id");
    }
}
