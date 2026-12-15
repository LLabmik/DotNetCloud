namespace DotNetCloud.Core.Events;

/// <summary>
/// Raised when a module-owned Files node is renamed from the Files surface.
/// </summary>
/// <remarks>
/// The owning module may mirror the display name back to its own record. The event carries the
/// core node id and the module record id the node references — never file bytes or user names.
/// </remarks>
public sealed record ModuleFileRenamedEvent : IEvent
{
    /// <summary>Event identifier.</summary>
    public Guid EventId { get; init; } = Guid.CreateVersion7();

    /// <summary>When the event was raised (UTC).</summary>
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    /// <summary>The Files node that was renamed.</summary>
    public required Guid FileNodeId { get; init; }

    /// <summary>The module that owns the referenced record.</summary>
    public required string ModuleId { get; init; }

    /// <summary>The module's stable identifier for the record.</summary>
    public required string ExternalId { get; init; }

    /// <summary>The new display name.</summary>
    public required string Name { get; init; }

    /// <summary>The user who renamed the node in Files.</summary>
    public required Guid RenamedByUserId { get; init; }
}

/// <summary>
/// Raised when a module-owned Files node is moved to the Files trash.
/// </summary>
public sealed record ModuleFileDeletedEvent : IEvent
{
    /// <summary>Event identifier.</summary>
    public Guid EventId { get; init; } = Guid.CreateVersion7();

    /// <summary>When the event was raised (UTC).</summary>
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    /// <summary>The Files node that was deleted.</summary>
    public required Guid FileNodeId { get; init; }

    /// <summary>The module that owns the referenced record.</summary>
    public required string ModuleId { get; init; }

    /// <summary>The module's stable identifier for the record.</summary>
    public required string ExternalId { get; init; }

    /// <summary>The user who deleted the node in Files.</summary>
    public required Guid DeletedByUserId { get; init; }
}
