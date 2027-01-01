using DotNetCloud.Core.Data.Entities.Admin;
using DotNetCloud.Core.Data.Entities.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DotNetCloud.Core.Data.Configuration.Admin;

/// <summary>
/// EF Core configuration for the <see cref="AdminCliHistoryEntry"/> entity.
/// </summary>
public sealed class AdminCliHistoryEntryConfiguration : IEntityTypeConfiguration<AdminCliHistoryEntry>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AdminCliHistoryEntry> builder)
    {
        builder.HasKey(entry => entry.Id);

        builder.Property(entry => entry.UserId)
            .IsRequired();

        builder.Property(entry => entry.CommandLine)
            .IsRequired()
            .HasMaxLength(2000);

        builder.Property(entry => entry.Risk)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(entry => entry.Status)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(entry => entry.StartedAtUtc)
            .IsRequired()
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.Property(entry => entry.FinishedAtUtc)
            .IsRequired(false);

        builder.Property(entry => entry.ExitCode)
            .IsRequired(false);

        builder.Property(entry => entry.DurationMs)
            .IsRequired(false);

        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(entry => entry.UserId)
            .HasConstraintName("fk_admin_cli_history_entries_asp_net_users_user_id")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(entry => new { entry.UserId, entry.StartedAtUtc })
            .HasDatabaseName("ix_admin_cli_history_entries_user_started");
    }
}
