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

        builder.Property(m => m.Content)
            .IsRequired();

        builder.Property(m => m.CreatedAt)
            .IsRequired()
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.Property(m => m.TokenCount);
        builder.Property(m => m.PromptTokens);
        builder.Property(m => m.ToolCallsJson);

        builder.Property(m => m.ToolCallId)
            .HasMaxLength(128);

        builder.Property(m => m.ToolName)
            .HasMaxLength(128);

        // Indexes
        builder.HasIndex(m => m.ConversationId)
            .HasDatabaseName("ix_ai_messages_conversation_id");

        builder.HasIndex(m => new { m.ConversationId, m.CreatedAt })
            .HasDatabaseName("ix_ai_messages_conversation_created");
    }
}
