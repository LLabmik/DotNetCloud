using System.Text;

namespace DotNetCloud.Core.Modules.Ui;

/// <summary>
/// Validates and expands module-relative path templates declared in a v2 manifest
/// (for example <c>fileHandlers[].openPath</c> and <c>embeds[].path</c>).
/// </summary>
/// <remarks>
/// A template is a module-relative path containing at most one resource placeholder:
/// <c>{externalId}</c> or the shorter alias <c>{id}</c>. The expanded value is URL-escaped and the
/// result can never leave the module's own proxy base: absolute URLs, protocol-relative paths,
/// backslashes, query/fragment delimiters and <c>..</c> segments are rejected.
/// </remarks>
public static class ModuleTemplatePath
{
    /// <summary>The canonical resource placeholder.</summary>
    public const string ExternalIdToken = "{externalId}";

    /// <summary>Short alias accepted for <see cref="ExternalIdToken"/>.</summary>
    public const string IdToken = "{id}";

    /// <summary>Maximum accepted template length.</summary>
    public const int MaxTemplateLength = 2048;

    /// <summary>Validates a path template.</summary>
    /// <param name="template">The declared template.</param>
    /// <param name="requireToken">Whether the template must contain a resource placeholder.</param>
    /// <param name="error">A human-readable reason when invalid.</param>
    /// <returns><see langword="true"/> when the template is safe to expand.</returns>
    public static bool IsValidTemplate(string? template, bool requireToken, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(template))
        {
            error = "path must not be empty.";
            return false;
        }

        if (template.Length > MaxTemplateLength)
        {
            error = $"path exceeds {MaxTemplateLength} characters.";
            return false;
        }

        if (template.Contains("://", StringComparison.Ordinal)
            || template.StartsWith("//", StringComparison.Ordinal)
            || template.Contains('\\', StringComparison.Ordinal)
            || template.Contains('?', StringComparison.Ordinal)
            || template.Contains('#', StringComparison.Ordinal))
        {
            error = "path must be a plain module-relative path (no scheme, query, fragment or backslash).";
            return false;
        }

        foreach (var ch in template)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                error = "path must not contain whitespace or control characters.";
                return false;
            }
        }

        var withoutLeading = template.TrimStart('/');
        var segments = withoutLeading.Split('/');
        foreach (var segment in segments)
        {
            if (segment is ".." or ".")
            {
                error = "path must not contain traversal segments.";
                return false;
            }
        }

        var seenTokens = 0;
        var index = 0;
        while (index < template.Length)
        {
            var open = template.IndexOf('{', index);
            if (open < 0)
            {
                break;
            }

            var close = template.IndexOf('}', open + 1);
            if (close < 0)
            {
                error = "path contains an unterminated placeholder.";
                return false;
            }

            var token = template[open..(close + 1)];
            if (token is not (ExternalIdToken or IdToken))
            {
                error = $"path contains an unknown placeholder '{token}'.";
                return false;
            }

            seenTokens++;
            index = close + 1;
        }

        if (requireToken && seenTokens == 0)
        {
            error = $"path must contain the resource placeholder '{ExternalIdToken}'.";
            return false;
        }

        if (seenTokens > 1)
        {
            error = "path may contain only one resource placeholder.";
            return false;
        }

        if (template.Contains('{', StringComparison.Ordinal) && seenTokens == 0)
        {
            error = "path contains an invalid placeholder.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Expands a validated template with a resource id.
    /// </summary>
    /// <param name="template">The template.</param>
    /// <param name="resourceId">The external resource identifier.</param>
    /// <returns>A rooted, module-relative path (for example <c>/boards/abc</c>).</returns>
    /// <exception cref="ArgumentException">When the template or resource id is invalid.</exception>
    public static string Expand(string template, string resourceId)
    {
        if (!IsValidTemplate(template, requireToken: true, out var error))
        {
            throw new ArgumentException(error ?? "Invalid path template.", nameof(template));
        }

        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new ArgumentException("A resource id is required.", nameof(resourceId));
        }

        // Uri.EscapeDataString leaves '.' unescaped, so a dot-only id would still form a traversal
        // segment once the URL is normalized.
        if (resourceId is "." or "..")
        {
            throw new ArgumentException("The resource id must not be a traversal segment.", nameof(resourceId));
        }

        var escaped = Uri.EscapeDataString(resourceId);
        var path = template
            .Replace(ExternalIdToken, escaped, StringComparison.Ordinal)
            .Replace(IdToken, escaped, StringComparison.Ordinal);

        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        // Collapse accidental duplicate slashes without touching the escaped value.
        var builder = new StringBuilder(path.Length);
        foreach (var ch in path)
        {
            if (ch == '/' && builder.Length > 0 && builder[^1] == '/')
            {
                continue;
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }
}
