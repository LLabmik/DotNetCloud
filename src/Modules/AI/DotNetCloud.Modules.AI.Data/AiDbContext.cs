using DotNetCloud.Core.Data.Configuration.Extensions;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Modules.AI.Data.Configuration;
using DotNetCloud.Modules.AI.Models;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Modules.AI.Data;

/// <summary>
/// EF Core DbContext for the AI module.
/// Manages conversation history and related entities.
/// </summary>
public class AiDbContext : DbContext
{
    private readonly ITableNamingStrategy _namingStrategy;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiDbContext"/> class.
    /// </summary>
    public AiDbContext(DbContextOptions<AiDbContext> options)
        : this(options, new PostgreSqlNamingStrategy())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AiDbContext"/> class with a specific naming strategy.
    /// </summary>
    public AiDbContext(DbContextOptions<AiDbContext> options, ITableNamingStrategy namingStrategy)
        : base(options)
    {
        _namingStrategy = namingStrategy;
    }

    /// <summary>Gets or sets the conversations.</summary>
    public DbSet<Conversation> Conversations => Set<Conversation>();

    /// <summary>Gets or sets the conversation messages.</summary>
    public DbSet<ConversationMessage> ConversationMessages => Set<ConversationMessage>();

    /// <summary>Gets or sets pending/decided administration-operation confirmations.</summary>
    public DbSet<AdminOperationConfirmation> AdminOperationConfirmations => Set<AdminOperationConfirmation>();

    /// <summary>Gets or sets pending/decided file-write confirmations.</summary>
    public DbSet<FileWriteConfirmation> FileWriteConfirmations => Set<FileWriteConfirmation>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Schema-neutral on purpose (Track C): a sandboxed module does not own the database, so it
        // must not name a schema. The connection string the core provisions pins search_path to the
        // schema the module owns, and unqualified DDL — including the migration-history table — lands
        // there. Naming a schema here would also require CREATE on the database, which the module
        // principal deliberately does not have (PostgreSQL 42501).
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfiguration(new ConversationConfiguration());
        modelBuilder.ApplyConfiguration(new ConversationMessageConfiguration());
        modelBuilder.ApplyConfiguration(new AdminOperationConfirmationConfiguration());
        modelBuilder.ApplyConfiguration(new FileWriteConfirmationConfiguration());

        SequentialGuidConfigurationExtensions.ApplySequentialGuidDefaults(modelBuilder, _namingStrategy.Provider);
    }
}
