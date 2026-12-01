namespace DotNetCloud.Modules.Email.Services;

/// <summary>
/// Raised when a folder cannot be created because the provider already has it.
/// </summary>
/// <remarks>
/// A dedicated type rather than a <see cref="DotNetCloud.Core.Errors.ValidationException"/>: the
/// controller must answer <c>409 Conflict</c> (not <c>400</c>), and a validation exception always
/// carries the generic validation error code, so it cannot express the distinction.
/// </remarks>
public sealed class EmailMailboxConflictException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="EmailMailboxConflictException"/> class.</summary>
    /// <param name="providerId">The provider id that already exists.</param>
    public EmailMailboxConflictException(string providerId)
        : base("A folder with that name already exists.")
    {
        ProviderId = providerId;
    }

    /// <summary>Gets the provider id that was already present.</summary>
    public string ProviderId { get; }
}
