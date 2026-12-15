using DotNetCloud.Core.Data.Entities.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DotNetCloud.Core.Data.Configuration.Modules;

/// <summary>
/// EF Core configuration for <see cref="ModuleShareLink"/>.
/// </summary>
public sealed class ModuleShareLinkConfiguration : IEntityTypeConfiguration<ModuleShareLink>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ModuleShareLink> builder)
    {
        builder.HasKey(link => link.Id);

        builder.Property(link => link.TokenHash)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(link => link.ModuleId)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(link => link.ResourceId)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(link => link.Scope)
            .IsRequired()
            .HasMaxLength(32);

        builder.Property(link => link.IssuedAtUtc)
            .IsRequired()
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.Property(link => link.Rotation)
            .IsRequired()
            .HasDefaultValue(0);

        builder.HasIndex(link => link.TokenHash)
            .IsUnique()
            .HasDatabaseName("uq_module_share_links_token_hash");

        builder.HasIndex(link => new { link.ModuleId, link.ResourceId })
            .HasDatabaseName("ix_module_share_links_module_resource");

        builder.HasIndex(link => link.CreatedByUserId)
            .HasDatabaseName("ix_module_share_links_created_by_user_id");

        builder.HasIndex(link => link.ModuleId)
            .HasDatabaseName("ix_module_share_links_module_id");

        builder.HasIndex(link => link.ExpiresAtUtc)
            .HasDatabaseName("ix_module_share_links_expires_at_utc");
    }
}
