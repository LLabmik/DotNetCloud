using DotNetCloud.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.ModulePackaging;

/// <summary>
/// Validates the <c>Modules:Store</c> trusted-key pins when the options are first read.
/// </summary>
/// <remarks>
/// A pin that is not a base64-encoded 32-byte Ed25519 public key can never verify anything, and the
/// resulting failure ("the signature does not verify") sends an operator looking at the store instead
/// of at their configuration. Validation never removes the pin — verification must keep failing closed
/// — it only turns a silent configuration error into one actionable log line per bad pin.
/// </remarks>
public sealed class ModuleStoreOptionsValidator : IValidateOptions<ModuleStoreOptions>
{
    private readonly ILogger<ModuleStoreOptionsValidator> _logger;

    /// <summary>Initializes a new instance of the <see cref="ModuleStoreOptionsValidator"/> class.</summary>
    /// <param name="logger">Logger for pin-validation warnings.</param>
    public ModuleStoreOptionsValidator(ILogger<ModuleStoreOptionsValidator> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc/>
    public ValidateOptionsResult Validate(string? name, ModuleStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        foreach (var problem in options.GetPinValidationProblems())
        {
            _logger.LogWarning("Modules:Store:TrustedKeys {Problem}", LogSanitizer.Sanitize(problem));
        }

        // Never fail startup: an operator must still be able to reach the admin page that fixes the
        // pin, and every verification path already fails closed on its own.
        return ValidateOptionsResult.Success;
    }
}
