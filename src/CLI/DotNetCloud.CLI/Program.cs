using System.CommandLine;
using DotNetCloud.CLI.Commands;
using DotNetCloud.CLI.Infrastructure;

public static class Program
{
    public static int Main(string[] args)
    {
        // A redirected stdout (the admin CLI web console) may inherit an OEM code page on Windows,
        // which would mangle the box-drawing/status glyphs. Decode as UTF-8 there.
        if (Console.IsOutputRedirected)
        {
            try
            {
                Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            }
            catch (IOException)
            {
                // No underlying stream (e.g. closed output) — keep the default encoding.
            }
        }

        // Resolve an explicit --config-dir first: the configuration directory is captured from the
        // environment the first time any configuration type is touched, and the sudo re-exec below
        // reads it as well. The option is then removed from the arguments, so it is accepted in any
        // position (including nested subcommands) — System.CommandLine does not inherit root options.
        if (CliArguments.TryGetConfigDirArgument(args, out var configDir))
        {
            Environment.SetEnvironmentVariable("DOTNETCLOUD_CONFIG_DIR", configDir);
            args = CliArguments.RemoveConfigDirArgument(args);
        }

        // On Linux, re-execute under sudo if not already root - but only for commands
        // that need to write to system directories. Read-only commands (--help, --version,
        // status, logs) should work without elevation, and so should a help request for a
        // command that otherwise needs root (e.g. `backup --help`).
        var readOnlyCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "--help", "-h", "-?", "--version", "status", "logs"
        };

        var commandName = CliArguments.FindCommandName(args);
        var needsRoot = commandName is not null
            && !readOnlyCommands.Contains(commandName)
            && !CliArguments.IsHelpOrVersionRequest(args);

        if (needsRoot)
        {
            var sudoResult = SudoHelper.ReExecWithSudo(args);
            if (sudoResult.HasValue)
            {
                return sudoResult.Value;
            }
        }

        var rootCommand = new RootCommand("DotNetCloud - self-hosted cloud platform management CLI");

        // Global option: which configuration directory this invocation operates on. The value is applied
        // to the environment in Main (see above) before any configuration is resolved.
        var configDirOption = new Option<string?>("--config-dir")
        {
            Description = "Configuration directory to operate on (overrides DOTNETCLOUD_CONFIG_DIR and the /etc/dotnetcloud default)"
        };
        rootCommand.Options.Add(configDirOption);

        // Setup wizard
        rootCommand.Subcommands.Add(SetupCommand.Create());

        // Database migrations
        rootCommand.Subcommands.Add(MigrateCommand.Create());

        // Service lifecycle
        rootCommand.Subcommands.Add(ServiceCommands.CreateStart());
        rootCommand.Subcommands.Add(ServiceCommands.CreateStop());
        rootCommand.Subcommands.Add(ServiceCommands.CreateStatus());
        rootCommand.Subcommands.Add(ServiceCommands.CreateRestart());

        // Module management
        rootCommand.Subcommands.Add(ModuleCommands.Create());

        // Module data-store lifecycle (isolated schemas / principals)
        rootCommand.Subcommands.Add(DataStoreCommands.Create());

        // Component management
        rootCommand.Subcommands.Add(ComponentCommands.Create());

        // Files module (default user content template)
        rootCommand.Subcommands.Add(DefaultContentCommands.Create());

        // Collabora CODE installation
        rootCommand.Subcommands.Add(CollaboraInstallCommand.Create());

        // Log viewing
        rootCommand.Subcommands.Add(LogCommands.Create());

        // Backup & restore
        rootCommand.Subcommands.Add(BackupCommands.Create());
        // Restore is also a top-level command so the documented `dotnetcloud restore <file>` works.
        rootCommand.Subcommands.Add(BackupCommands.CreateRestoreCommand());

        // Certificate management
        rootCommand.Subcommands.Add(CertRenewCommand.Create());

        // Miscellaneous
        rootCommand.Subcommands.Add(MiscCommands.CreateUpdate());
        rootCommand.Subcommands.Add(MiscCommands.CreateVersion());

        return rootCommand.Parse(args).Invoke();
    }
}
