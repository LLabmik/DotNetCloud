using DotNetCloud.Modules.AI.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DotNetCloud.Modules.AI.Data.Configuration;

/// <summary>
/// EF Core entity configuration for <see cref="AdminOperationConfirmation"/>.
/// </summary>
public sealed class AdminOperationConfirmationConfiguration : IEntityTypeConfiguration<AdminOperationConfirmation>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AdminOperationConfirmation> builder)
    {
        builder.HasKey(c => c.Id);

        builder.Property(c => c.ToolCallId).IsRequired().HasMaxLength(200);
        builder.Property(c => c.Operation).IsRequired().HasMaxLength(64);
        builder.Property(c => c.ModuleId).HasMaxLength(200);
        builder.Property(c => c.Level).HasMaxLength(32);
        builder.Property(c => c.Summary).IsRequired().HasMaxLength(500);

        // Concurrency token: claim/decline/expire transitions write with WHERE Status = original,
        // so only one concurrent decision can win and a mutating operation executes at most once.
        builder.Property(c => c.Status).IsRequired().HasMaxLength(20).IsConcurrencyToken();
        builder.Property(c => c.OutcomeStatus).HasMaxLength(32);
        builder.Property(c => c.OutcomeError).HasMaxLength(1000);

        builder.HasOne(c => c.Conversation)
            .WithMany()
            .HasForeignKey(c => c.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(c => new { c.ConversationId, c.ToolCallId })
            .IsUnique()
            .HasDatabaseName("ix_ai_admin_confirmations_conversation_tool_call");

        builder.HasIndex(c => c.Status)
            .HasDatabaseName("ix_ai_admin_confirmations_status");
    }
}
