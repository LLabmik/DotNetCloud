using DotNetCloud.Core.Events;
using DotNetCloud.Core.Events.Search;
using DotNetCloud.Core.Modules;

namespace DotNetCloud.Modules.Email;

/// <summary>
/// Module manifest for the Email module.
/// Declares capabilities, published events, and subscribed events.
/// </summary>
public sealed class EmailModuleManifest : IModuleManifest
{
    /// <inheritdoc />
    public string Id => "dotnetcloud.email";

    /// <inheritdoc />
    public string Name => "Email";

    /// <inheritdoc />
    public string Version => "1.2.5";

    /// <inheritdoc />
    public IReadOnlyCollection<string> RequiredCapabilities => new[]
    {
        nameof(Core.Capabilities.IAuditLogger),
        nameof(Core.Capabilities.ISearchProvider),
        nameof(Core.Capabilities.IFileDirectory),
        nameof(Core.Capabilities.IFileWriter)
    };

    /// <summary>
    /// The user consent scopes the module declares in manifest.json.
    /// </summary>
    public IReadOnlyCollection<string> UserConsentScopes => new[]
    {
        "mail:read",
        "mail:write",
        "files:read",
        "files:write"
    };

    /// <inheritdoc />
    public IReadOnlyCollection<string> PublishedEvents => new[]
    {
        nameof(EmailAccountAddedEvent),
        nameof(EmailAccountRemovedEvent),
        nameof(EmailThreadCreatedEvent),
        nameof(EmailMessageReceivedEvent),
        nameof(EmailSentEvent),
        nameof(EmailRuleTriggeredEvent),
        nameof(SearchIndexRequestEvent)
    };

    /// <inheritdoc />
    public IReadOnlyCollection<string> SubscribedEvents => [];
}
