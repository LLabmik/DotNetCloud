namespace DotNetCloud.CLI.Infrastructure;

/// <summary>
/// Provides formatted console output helpers for the CLI tool.
/// </summary>
internal static class ConsoleOutput
{
    /// <summary>
    /// Writes an ANSI SGR color sequence, or falls back to the console API when output is an
    /// interactive terminal. ANSI is emitted for redirected output (the admin CLI page reads the
    /// pipe) unless <c>DOTNETCLOUD_NO_COLOR=1</c>; <c>DOTNETCLOUD_FORCE_COLOR=1</c> forces it.
    /// </summary>
    internal static bool ShouldEmitAnsi
    {
        get
        {
            var force = Environment.GetEnvironmentVariable("DOTNETCLOUD_FORCE_COLOR");
            if (force == "1")
            {
                return true;
            }
            if (force == "0" || Environment.GetEnvironmentVariable("DOTNETCLOUD_NO_COLOR") == "1")
            {
                return false;
            }
            return Console.IsOutputRedirected;
        }
    }

    internal static string AnsiCode(ConsoleColor color) => color switch
    {
        ConsoleColor.Black => "30",
        ConsoleColor.DarkRed => "31",
        ConsoleColor.DarkGreen => "32",
        ConsoleColor.DarkYellow => "33",
        ConsoleColor.DarkBlue => "34",
        ConsoleColor.DarkMagenta => "35",
        ConsoleColor.DarkCyan => "36",
        ConsoleColor.Gray => "37",
        ConsoleColor.DarkGray => "90",
        ConsoleColor.Red => "91",
        ConsoleColor.Green => "92",
        ConsoleColor.Yellow => "93",
        ConsoleColor.Blue => "94",
        ConsoleColor.Magenta => "95",
        ConsoleColor.Cyan => "96",
        ConsoleColor.White => "97",
        _ => "0"
    };

    private static void SetColor(ConsoleColor color)
    {
        if (ShouldEmitAnsi)
        {
            Console.Write($"\u001b[{AnsiCode(color)}m");
        }
        else
        {
            Console.ForegroundColor = color;
        }
    }

    private static void ResetColor()
    {
        if (ShouldEmitAnsi)
        {
            Console.Write("\u001b[0m");
        }
        else
        {
            Console.ResetColor();
        }
    }

    /// <summary>
    /// Writes a header banner to the console.
    /// </summary>
    public static void WriteHeader(string title)
    {
        SetColor(ConsoleColor.Cyan);
        Console.WriteLine();
        Console.WriteLine($"  ╔══════════════════════════════════════════╗");
        Console.WriteLine($"  ║  {title,-40}║");
        Console.WriteLine($"  ╚══════════════════════════════════════════╝");
        ResetColor();
        Console.WriteLine();
    }

    /// <summary>
    /// Writes a success message to the console.
    /// </summary>
    public static void WriteSuccess(string message)
    {
        SetColor(ConsoleColor.Green);
        Console.Write("  ✓ ");
        ResetColor();
        Console.WriteLine(message);
    }

    /// <summary>
    /// Writes an error message to the console.
    /// </summary>
    public static void WriteError(string message)
    {
        SetColor(ConsoleColor.Red);
        Console.Write("  ✗ ");
        ResetColor();
        Console.WriteLine(message);
    }

    /// <summary>
    /// Writes a warning message to the console.
    /// </summary>
    public static void WriteWarning(string message)
    {
        SetColor(ConsoleColor.Yellow);
        Console.Write("  ⚠ ");
        ResetColor();
        Console.WriteLine(message);
    }

    /// <summary>
    /// Writes an informational message to the console.
    /// </summary>
    public static void WriteInfo(string message)
    {
        SetColor(ConsoleColor.Blue);
        Console.Write("  ℹ ");
        ResetColor();
        Console.WriteLine(message);
    }

    /// <summary>
    /// Writes a step indicator during setup/wizard flows.
    /// </summary>
    public static void WriteStep(int current, int total, string description)
    {
        SetColor(ConsoleColor.DarkCyan);
        Console.Write($"  [{current}/{total}] ");
        ResetColor();
        Console.WriteLine(description);
    }

    /// <summary>
    /// Writes a simple table to the console.
    /// </summary>
    public static void WriteTable(string[] headers, List<string[]> rows)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);

        // Calculate column widths
        var widths = new int[headers.Length];
        for (var i = 0; i < headers.Length; i++)
        {
            widths[i] = headers[i].Length;
        }

        foreach (var row in rows)
        {
            for (var i = 0; i < Math.Min(row.Length, headers.Length); i++)
            {
                widths[i] = Math.Max(widths[i], (row[i] ?? "").Length);
            }
        }

        // Print header
        SetColor(ConsoleColor.DarkGray);
        Console.Write("  ");
        for (var i = 0; i < headers.Length; i++)
        {
            Console.Write(headers[i].PadRight(widths[i] + 2));
        }
        Console.WriteLine();

        // Print separator
        Console.Write("  ");
        for (var i = 0; i < headers.Length; i++)
        {
            Console.Write(new string('─', widths[i] + 2));
        }
        Console.WriteLine();
        ResetColor();

        // Print rows
        foreach (var row in rows)
        {
            Console.Write("  ");
            for (var i = 0; i < headers.Length; i++)
            {
                var value = i < row.Length ? row[i] ?? "" : "";
                Console.Write(value.PadRight(widths[i] + 2));
            }
            Console.WriteLine();
        }
    }

    /// <summary>
    /// Writes a key-value pair detail line.
    /// </summary>
    public static void WriteDetail(string label, string value)
    {
        SetColor(ConsoleColor.DarkGray);
        Console.Write($"  {label}: ");
        ResetColor();
        Console.WriteLine(value);
    }

    /// <summary>
    /// Writes a status indicator with color based on status text.
    /// </summary>
    public static string FormatStatus(string status)
    {
        return status.ToUpperInvariant() switch
        {
            "RUNNING" or "ENABLED" or "HEALTHY" or "STARTED" => $"\u001b[32m●\u001b[0m {status}",
            "STOPPED" or "DISABLED" => $"\u001b[90m○\u001b[0m {status}",
            "DEGRADED" or "WARNING" or "WAITINGFORRESTART" => $"\u001b[33m●\u001b[0m {status}",
            "FAILED" or "CRASHED" or "UNHEALTHY" or "ERROR" => $"\u001b[31m●\u001b[0m {status}",
            "STARTING" or "STOPPING" => $"\u001b[36m◐\u001b[0m {status}",
            _ => $"  {status}"
        };
    }

    /// <summary>
    /// Prompts the user for input and returns the entered value.
    /// </summary>
    public static string Prompt(string message, string? defaultValue = null)
    {
        if (defaultValue is not null)
        {
            SetColor(ConsoleColor.DarkGray);
            Console.Write($"  {message} [{defaultValue}]: ");
        }
        else
        {
            SetColor(ConsoleColor.DarkGray);
            Console.Write($"  {message}: ");
        }
        ResetColor();

        var input = Console.ReadLine()?.Trim();
        return string.IsNullOrEmpty(input) ? defaultValue ?? string.Empty : input;
    }

    /// <summary>
    /// Prompts the user for a password (input is masked).
    /// </summary>
    public static string PromptPassword(string message)
    {
        SetColor(ConsoleColor.DarkGray);
        Console.Write($"  {message}: ");
        ResetColor();
        // Console.ReadKey throws when stdin is a pipe (the admin CLI page spawns the binary with
        // redirected streams). Fall back to a line read — the pipe already does not echo input.
        if (Console.IsInputRedirected)
        {
            return ReadRedirectedPassword(Console.ReadLine);
        }

        var password = string.Empty;
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                break;
            }
            if (key.Key == ConsoleKey.Backspace && password.Length > 0)
            {
                password = password[..^1];
                Console.Write("\b \b");
            }
            else if (!char.IsControl(key.KeyChar))
            {
                password += key.KeyChar;
                Console.Write('*');
            }
        }

        return password;
    }

    /// <summary>
    /// Reads a password line when stdin is redirected (no key-based masking is possible).
    /// </summary>
    internal static string ReadRedirectedPassword(Func<string?> readLine)
    {
        ArgumentNullException.ThrowIfNull(readLine);
        return readLine()?.Trim() ?? string.Empty;
    }

    /// <summary>
    /// Prompts the user for a yes/no confirmation.
    /// </summary>
    public static bool PromptConfirm(string message, bool defaultValue = false)
    {
        var hint = defaultValue ? "[Y/n]" : "[y/N]";
        SetColor(ConsoleColor.DarkGray);
        Console.Write($"  {message} {hint}: ");
        ResetColor();

        var input = Console.ReadLine()?.Trim().ToUpperInvariant();
        return input switch
        {
            "Y" or "YES" => true,
            "N" or "NO" => false,
            _ => defaultValue
        };
    }

    /// <summary>
    /// Prompts the user to select from a list of options.
    /// </summary>
    /// <param name="message">The prompt message.</param>
    /// <param name="options">Available options to display.</param>
    /// <param name="defaultIndex">
    /// Zero-based index of the pre-selected option. When set, pressing Enter
    /// without typing a number returns this index. Pass <c>-1</c> for no default.
    /// </param>
    public static int PromptChoice(string message, string[] options, int defaultIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(options);

        SetColor(ConsoleColor.DarkGray);
        Console.WriteLine($"  {message}");
        ResetColor();

        for (var i = 0; i < options.Length; i++)
        {
            var marker = i == defaultIndex ? "*" : " ";
            Console.WriteLine($"   {marker}{i + 1}. {options[i]}");
        }

        while (true)
        {
            var defaultHint = defaultIndex >= 0 ? $" [{defaultIndex + 1}]" : "";
            SetColor(ConsoleColor.DarkGray);
            Console.Write($"  Choice{defaultHint}: ");
            ResetColor();

            var input = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(input) && defaultIndex >= 0)
            {
                return defaultIndex;
            }

            if (int.TryParse(input, out var choice) && choice >= 1 && choice <= options.Length)
            {
                return choice - 1;
            }

            WriteError($"Please enter a number between 1 and {options.Length}.");
        }
    }
}
