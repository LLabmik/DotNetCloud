using DotNetCloud.Core.Errors;

namespace DotNetCloud.Modules.Email.Services;

/// <summary>
/// Validates a folder name before it is sent to a mail provider.
/// </summary>
/// <remarks>
/// IMAP and Gmail use different separators (<c>/</c> on most servers, <c>/</c> for Gmail labels), so a
/// name that contains a separator would silently create a different path than the one the user asked
/// for. Both separators are therefore rejected on every provider; nesting is expressed with the
/// parent-folder field, never inside the name.
/// </remarks>
public static class EmailMailboxName
{
    /// <summary>The maximum accepted folder-name length, matching the column limit.</summary>
    public const int MaxLength = 200;

    /// <summary>Normalises a user-entered folder name by trimming surrounding whitespace.</summary>
    /// <param name="name">The raw name.</param>
    /// <returns>The trimmed name.</returns>
    public static string Normalize(string? name) => (name ?? string.Empty).Trim();

    /// <summary>Decides whether a folder name can be created on any supported provider.</summary>
    /// <param name="name">The raw name.</param>
    /// <returns><see langword="true"/> when the name is usable.</returns>
    public static bool IsValid(string? name)
    {
        var value = Normalize(name);

        if (value.Length == 0 || value.Length > MaxLength)
            return false;

        if (value is "." or "..")
            return false;

        foreach (var character in value)
        {
            if (character is '/' or '\\' || char.IsControl(character))
                return false;
        }

        return true;
    }

    /// <summary>Throws a validation error when the name cannot be used.</summary>
    /// <param name="name">The raw name.</param>
    /// <exception cref="ValidationException">The name is empty, too long, or contains a separator.</exception>
    public static void Validate(string? name)
    {
        if (!IsValid(name))
        {
            throw new ValidationException(
                "name",
                "Folder names cannot be empty, longer than 200 characters, or contain slashes or control characters.");
        }
    }
}
