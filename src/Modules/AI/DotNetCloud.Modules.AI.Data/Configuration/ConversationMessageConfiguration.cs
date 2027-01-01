using DotNetCloud.Modules.AI.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DotNetCloud.Modules.AI.Data.Configuration;

/// <summary>
/// EF Core entity configuration for <see cref="ConversationMessage"/>.
/// </summary>
public sealed class ConversationMessageConfiguration : IEntityTypeConfiguration<ConversationMessage>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ConversationMessage> builder)
    {
        builder.HasKey(m => m.Id);

        builder.Property(m => m.Role)
            .IsRequired()
            .HasMaxLength(20);

        // Concurrency token: a pending admin-operation proposal is claimed by writing its new
        // Content; the UPDATE matches only while the row still holds the pending proposal, so two
        // confirmations cannot both execute it.
        builder.Property(m => m.Content)
            .IsRequired()
            .IsConcurrencyToken();

        builder.Property(m => m.CreatedAt)
            .IsRequired()
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.Property(m => m.TokenCount);
        builder.Property(m => m.PromptTokens);

        builder.Property(m => m.ToolCallsJson);
        builder.Property(m => m.ToolCallId)
            .HasMaxLength(64);
        builder.Property(m => m.ToolName)
            .HasMaxLength(128);

        // Indexes
        builder.HasIndex(m => m.ConversationId)
            .HasDatabaseName("ix_ai_messages_conversation_id");

        builder.HasIndex(m => new { m.ConversationId, m.CreatedAt })
            .HasDatabaseName("ix_ai_messages_conversation_created");
    }
}
