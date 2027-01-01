using DotNetCloud.Modules.AI.Services;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Resolves the tools available to one model request. Availability is checked per call (consent,
/// role and conversation mode) and never cached across requests.
/// </summary>
public sealed class AiToolRegistry : IAiToolRegistry
{
    private readonly IReadOnlyList<IAiTool> _tools;

    /// <summary>Initializes a new instance of the <see cref="AiToolRegistry"/> class.</summary>
    /// <param name="tools">All registered tools.</param>
    public AiToolRegistry(IEnumerable<IAiTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _tools = tools.ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IAiTool>> GetAvailableAsync(
        AiToolRequestContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var available = new List<IAiTool>(_tools.Count);
        foreach (var tool in _tools)
        {
            if (await tool.IsAvailableAsync(context, cancellationToken))
            {
                available.Add(tool);
            }
        }

        return available;
    }

    /// <inheritdoc />
    public async Task<IAiTool?> FindAsync(
        AiToolRequestContext context,
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        foreach (var tool in _tools)
        {
            if (!string.Equals(tool.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Re-check availability at execution time: a tool must never run for a request it
            // would not have been offered to.
            return await tool.IsAvailableAsync(context, cancellationToken) ? tool : null;
        }

        return null;
    }
}
