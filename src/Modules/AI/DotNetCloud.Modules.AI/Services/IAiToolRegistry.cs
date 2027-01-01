namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Resolves the tools available to one model request and by name at execution time.
/// </summary>
public interface IAiToolRegistry
{
    /// <summary>
    /// The tools available for the given request context, in registration order.
    /// </summary>
    /// <param name="context">The request context (acting user, conversation mode).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<IAiTool>> GetAvailableAsync(
        AiToolRequestContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds one available tool by name. Returns <see langword="null"/> when the tool is unknown
    /// or not available for the given context.
    /// </summary>
    /// <param name="context">The request context (acting user, conversation mode).</param>
    /// <param name="name">Tool name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IAiTool?> FindAsync(
        AiToolRequestContext context,
        string name,
        CancellationToken cancellationToken = default);
}
