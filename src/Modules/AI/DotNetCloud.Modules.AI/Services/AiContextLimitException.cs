namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Raised when the provider reports that the prompt exceeds the model context window or stops
/// generation because the answer hit the context length. The caller may hard-drop old exchanges
/// and retry once.
/// </summary>
public sealed class AiContextLimitException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="AiContextLimitException"/> class.</summary>
    /// <param name="message">The error message.</param>
    public AiContextLimitException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="AiContextLimitException"/> class.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The underlying exception, if any.</param>
    public AiContextLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
