namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>Result of validating an Admin CLI command line against the catalog.</summary>
/// <param name="Success">Whether the command is allowed and well formed.</param>
/// <param name="Error">Validation error message when <paramref name="Success"/> is false.</param>
/// <param name="Definition">Matched catalog definition.</param>
/// <param name="Arguments">Normalized CLI argument list (definition tokens + validated args).</param>
/// <param name="DisplayCommand">Human-readable command line for history/audit.</param>
public sealed record AdminCliParseResult(
    bool Success,
    string? Error,
    AdminCliCommandDefinition? Definition,
    IReadOnlyList<string> Arguments,
    string DisplayCommand)
{
    /// <summary>Creates a failure result.</summary>
    public static AdminCliParseResult Fail(string error, string displayCommand) =>
        new(false, error, null, [], displayCommand);

    /// <summary>Creates a success result.</summary>
    public static AdminCliParseResult Ok(AdminCliCommandDefinition definition, IReadOnlyList<string> arguments, string displayCommand) =>
        new(true, null, definition, arguments, displayCommand);
}

/// <summary>
/// Validates a typed command line against <see cref="AdminCliCommandCatalog"/> and the configured
/// path roots. Tokens are passed to the CLI via <c>ProcessStartInfo.ArgumentList</c>, never a shell.
/// </summary>
public sealed class AdminCliCommandPolicy
{
    private const int MaxCommandLength = 2000;
    private const int MaxTokenCount = 128;

    private readonly AdminCliOptions _options;
    private readonly string _workingDirectory;
    private readonly bool _isWindows;

    /// <summary>Initializes a new instance of the <see cref="AdminCliCommandPolicy"/> class.</summary>
    public AdminCliCommandPolicy(AdminCliOptions options, string workingDirectory)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _workingDirectory = workingDirectory ?? throw new ArgumentNullException(nameof(workingDirectory));
        _isWindows = OperatingSystem.IsWindows();
    }

    /// <summary>Gets the allowed path roots for this instance.</summary>
    public IReadOnlyList<string> AllowedPathRoots => ComputeAllowedPathRoots(_options, _isWindows);

    /// <summary>Parses and validates a typed command line.</summary>
    public AdminCliParseResult Parse(string? input)
    {
        var display = (input ?? string.Empty).Trim();
        if (display.Length == 0)
        {
            return AdminCliParseResult.Fail("Enter a command. Press Enter on an empty prompt to list commands.", display);
        }

        if (display.Length > MaxCommandLength)
        {
            return AdminCliParseResult.Fail($"Command is too long (maximum {MaxCommandLength} characters).", display[..MaxCommandLength]);
        }

        foreach (var c in display)
        {
            if (char.IsControl(c))
            {
                return AdminCliParseResult.Fail("Command contains control characters.", display);
            }
        }

        if (!Tokenize(display, out var tokens, out var tokenError))
        {
            return AdminCliParseResult.Fail(tokenError ?? "Invalid quoting in command.", display);
        }

        if (tokens.Count == 0)
        {
            return AdminCliParseResult.Fail("Enter a command.", display);
        }

        if (tokens.Count > MaxTokenCount)
        {
            return AdminCliParseResult.Fail("Too many arguments.", display);
        }

        if (!AdminCliCommandCatalog.TryMatch(tokens, out var definition, out var matchedCount, out var matchError) || definition is null)
        {
            return AdminCliParseResult.Fail(matchError ?? "Unknown command.", display);
        }

        // Options narrowing configured by the administrator: can only narrow, never widen.
        if (_options.AllowedCommands.Count > 0
            && !_options.AllowedCommands.Any(allowed =>
                string.Equals(allowed.Trim(), definition.Path, StringComparison.OrdinalIgnoreCase)))
        {
            return AdminCliParseResult.Fail($"Command '{definition.Path}' is disabled by server configuration.", display);
        }

        var roots = AllowedPathRoots;
        var normalized = new List<string>(definition.Tokens);
        var positionalIndex = 0;

        for (var i = matchedCount; i < tokens.Count; i++)
        {
            var token = tokens[i];

            if (token.StartsWith("-", StringComparison.Ordinal) && token.Length > 1)
            {
                if (!TryParseOption(definition, token, out var spec, out var inlineValue, out var optionError) || spec is null)
                {
                    return AdminCliParseResult.Fail(optionError ?? $"Unknown option '{token}' for '{definition.Path}'.", display);
                }

                normalized.Add(spec.Names[0]);

                if (!spec.TakesValue)
                {
                    if (!string.IsNullOrEmpty(inlineValue))
                    {
                        return AdminCliParseResult.Fail($"Option '{spec.Names[0]}' does not take a value.", display);
                    }

                    continue;
                }

                string? value;
                if (inlineValue is not null)
                {
                    value = inlineValue;
                }
                else
                {
                    if (i + 1 >= tokens.Count)
                    {
                        return AdminCliParseResult.Fail($"Option '{spec.Names[0]}' requires a value.", display);
                    }

                    value = tokens[++i];
                }

                if (!TryNormalizeValue(value, spec.AllowedValues, spec.IsPath, roots, out var normalizedValue, out var valueError))
                {
                    return AdminCliParseResult.Fail(valueError ?? $"Invalid value for '{spec.Names[0]}'.", display);
                }

                normalized.Add(normalizedValue);
            }
            else
            {
                if (positionalIndex >= definition.Arguments.Length)
                {
                    return AdminCliParseResult.Fail($"Too many arguments for '{definition.Path}'. Usage: {definition.Usage}", display);
                }

                var argSpec = definition.Arguments[positionalIndex++];
                if (!TryNormalizeValue(token, argSpec.AllowedValues, argSpec.IsPath, roots, out var normalizedValue, out var valueError))
                {
                    return AdminCliParseResult.Fail(valueError ?? $"Invalid argument '{argSpec.Name}'.", display);
                }

                normalized.Add(normalizedValue);
            }
        }

        for (var i = positionalIndex; i < definition.Arguments.Length; i++)
        {
            if (definition.Arguments[i].Required)
            {
                return AdminCliParseResult.Fail($"Missing required argument '{definition.Arguments[i].Name}'. Usage: {definition.Usage}", display);
            }
        }

        return AdminCliParseResult.Ok(definition, normalized, string.Join(' ', normalized));
    }

    /// <summary>Gets the default backup directory under the data directory root.</summary>
    internal static string GetDefaultBackupRoot(bool isWindows)
    {
        var dataDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
        if (string.IsNullOrWhiteSpace(dataDir))
        {
            dataDir = isWindows
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "dotnetcloud")
                : "/var/lib/dotnetcloud";
        }

        return Path.Combine(dataDir, "backups");
    }

    /// <summary>Computes the allowed path roots, adding the default backup directory.</summary>
    internal static IReadOnlyList<string> ComputeAllowedPathRoots(AdminCliOptions options, bool isWindows)
    {
        var roots = new List<string>();

        void AddRoot(string? root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(root);
                if (!roots.Contains(full, isWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
                {
                    roots.Add(full);
                }
            }
            catch
            {
                // Ignore malformed configured roots.
            }
        }

        foreach (var root in options.AllowedPathRoots)
        {
            AddRoot(root);
        }

        AddRoot(GetDefaultBackupRoot(isWindows));
        return roots;
    }

    private static bool TryParseOption(
        AdminCliCommandDefinition definition,
        string token,
        out AdminCliOptionSpec? spec,
        out string? inlineValue,
        out string? error)
    {
        spec = null;
        inlineValue = null;
        error = null;

        var name = token;
        var equals = token.IndexOf('=');
        if (equals > 0)
        {
            name = token[..equals];
            inlineValue = token[(equals + 1)..];
        }

        foreach (var candidate in definition.Options)
        {
            if (candidate.Names.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
            {
                spec = candidate;
                break;
            }
        }

        if (spec is null)
        {
            error = $"Unknown option '{name}' for '{definition.Path}'. Usage: {definition.Usage}";
            return false;
        }

        return true;
    }

    private bool TryNormalizeValue(
        string value,
        string[]? allowedValues,
        bool isPath,
        IReadOnlyList<string> roots,
        out string normalized,
        out string? error)
    {
        normalized = value;
        error = null;

        if (allowedValues is { Length: > 0 })
        {
            var match = allowedValues.FirstOrDefault(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                error = $"Value '{value}' is not allowed (expected: {string.Join(", ", allowedValues)}).";
                return false;
            }

            normalized = match;
        }

        if (isPath)
        {
            if (!AdminCliPathGuard.TryValidate(value, roots, _workingDirectory, out normalized, out error))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Splits a command line into tokens, honouring single and double quotes.</summary>
    internal static bool Tokenize(string command, out List<string> tokens, out string? error)
    {
        tokens = [];
        error = null;
        var current = new System.Text.StringBuilder();
        var inQuote = '\0';
        var tokenStarted = false;

        foreach (var c in command)
        {
            if (inQuote != '\0')
            {
                if (c == inQuote)
                {
                    inQuote = '\0';
                }
                else
                {
                    current.Append(c);
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                inQuote = c;
                tokenStarted = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (tokenStarted)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    tokenStarted = false;
                }

                continue;
            }

            tokenStarted = true;
            current.Append(c);
        }

        if (inQuote != '\0')
        {
            error = "Unterminated quote in command.";
            return false;
        }

        if (tokenStarted)
        {
            tokens.Add(current.ToString());
        }

        return true;
    }
}

/// <summary>
/// Path containment helper for path-valued Admin CLI arguments.
/// </summary>
internal static class AdminCliPathGuard
{
    /// <summary>
    /// Resolves a path and verifies it stays inside one of the allowed roots.
    /// Uses a non-weak directory-boundary containment check (CodeQL-safe).
    /// </summary>
    internal static bool TryValidate(
        string input,
        IReadOnlyList<string> roots,
        string workingDirectory,
        out string normalized,
        out string? error)
    {
        normalized = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(input) || input.Contains('\0'))
        {
            error = "Path is empty or invalid.";
            return false;
        }

        var isWindows = OperatingSystem.IsWindows();

        if (isWindows)
        {
            if (input.StartsWith(@"\\", StringComparison.Ordinal))
            {
                error = "UNC and device paths are not allowed.";
                return false;
            }

            // Reject alternate data streams (colon after the drive letter).
            var firstColon = input.IndexOf(':');
            if (firstColon >= 0 && input.IndexOf(':', firstColon + 1) >= 0)
            {
                error = "Alternate data streams are not allowed.";
                return false;
            }
        }

        string full;
        try
        {
            full = Path.GetFullPath(input, workingDirectory);
        }
        catch
        {
            error = "Path is invalid.";
            return false;
        }

        foreach (var root in roots)
        {
            string rootFull;
            try
            {
                rootFull = Path.GetFullPath(root);
            }
            catch
            {
                continue;
            }

            var separator = Path.DirectorySeparatorChar;
            var rootPrefix = rootFull.TrimEnd(separator, Path.AltDirectorySeparatorChar) + separator;
            var comparison = isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            if (string.Equals(full.TrimEnd(separator, Path.AltDirectorySeparatorChar), rootFull.TrimEnd(separator, Path.AltDirectorySeparatorChar), comparison)
                || full.StartsWith(rootPrefix, comparison))
            {
                normalized = full;
                return true;
            }
        }

        error = "Path is outside the allowed directories. Configure AdminCli:AllowedPathRoots to allow additional locations.";
        return false;
    }
}
