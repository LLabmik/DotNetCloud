using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Settings;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Server.ModuleLoading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Tests.ModuleLoading;

/// <summary>
/// Regression tests for cs/log-forging: module ids and module file paths originate
/// from module manifests, so they must be sanitized before they reach a logger.
/// </summary>
[TestClass]
public class ModuleConfigurationLoaderTests
{
    private string _tempRoot = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "dotnetcloud-tests", Guid.CreateVersion7().ToString());
        Directory.CreateDirectory(_tempRoot);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public async Task LoadConfigurationAsync_ModuleIdWithNewlines_LogMessagesRemainSingleLine()
    {
        var logger = new CapturingLogger<ModuleConfigurationLoader>();
        var loader = CreateLoader(logger);
        var moduleId = "test.module\r\nFORGED-LOG-ENTRY-ONE";
        // Windows forbids newline characters in file names, so the hostile path is used as a
        // string only: the loader logs it when appsettings.json is absent.
        var moduleDirectory = Path.Combine(_tempRoot, "module\nFORGED-LOG-ENTRY-TWO");

        await loader.LoadConfigurationAsync(moduleId, moduleDirectory);

        Assert.AreNotEqual(0, logger.Messages.Count);
        AssertAllMessagesAreSingleLine(logger.Messages);
    }

    [TestMethod]
    public async Task LoadConfigurationAsync_InvalidAppSettingsJson_LogsSanitizedModuleIdAndPath()
    {
        var logger = new CapturingLogger<ModuleConfigurationLoader>();
        var loader = CreateLoader(logger);
        var moduleId = "test.module\r\nFORGED-LOG-ENTRY";
        // The invalid appsettings.json has to exist: Windows cannot create a directory whose name
        // contains CR/LF, so the path-newline case runs on Unix only.
        var moduleDirectory = CreateModuleDirectory(OperatingSystem.IsWindows() ? "module-invalid" : "module\r");
        await File.WriteAllTextAsync(Path.Combine(moduleDirectory, "appsettings.json"), "{ not valid json");

        await loader.LoadConfigurationAsync(moduleId, moduleDirectory);

        Assert.IsTrue(logger.Messages.Any(m => m.Contains("Failed to parse appsettings.json")),
            "Expected the parse-failure log entry to be written.");
        AssertAllMessagesAreSingleLine(logger.Messages);
    }

    [TestMethod]
    public async Task LoadConfigurationAsync_ValidAppSettingsFileAndSystemSettings_LogsEveryEntryOnOneLine()
    {
        var logger = new CapturingLogger<ModuleConfigurationLoader>();
        var dbName = $"config-loader-{Guid.CreateVersion7()}";
        var moduleId = "test.module\nFORGED-LOG-ENTRY";
        var moduleDirectory = CreateModuleDirectory("module");
        await File.WriteAllTextAsync(
            Path.Combine(moduleDirectory, "appsettings.json"),
            """{ "Feature": { "Enabled": "true" } }""");

        await using (var seedContext = CreateDbContext(dbName))
        {
            seedContext.SystemSettings.Add(new SystemSetting
            {
                Module = moduleId,
                Key = "Feature:Enabled",
                Value = "false",
            });
            await seedContext.SaveChangesAsync();
        }

        await using var dbContext = CreateDbContext(dbName);
        var configuration = new ConfigurationBuilder().Build();
        var loader = new ModuleConfigurationLoader(logger, dbContext, configuration);

        var result = await loader.LoadConfigurationAsync(moduleId, moduleDirectory);

        Assert.AreEqual("false", result["Feature:Enabled"]);
        Assert.IsTrue(logger.Messages.Any(m => m.Contains("Loaded 1 settings from")),
            "Expected the appsettings.json load entry to be written.");
        Assert.IsTrue(logger.Messages.Any(m => m.Contains("Loaded 1 system settings for module")),
            "Expected the system-settings load entry to be written.");
        AssertAllMessagesAreSingleLine(logger.Messages);
    }

    private static void AssertAllMessagesAreSingleLine(IReadOnlyList<string> messages)
    {
        foreach (var message in messages)
        {
            Assert.IsFalse(
                message.Contains('\r') || message.Contains('\n'),
                $"Log entry contains a line break and could be used for log forging: {message}");
        }
    }

    private ModuleConfigurationLoader CreateLoader(CapturingLogger<ModuleConfigurationLoader> logger)
    {
        var dbContext = CreateDbContext($"config-loader-{Guid.CreateVersion7()}");
        var configuration = new ConfigurationBuilder().Build();
        return new ModuleConfigurationLoader(logger, dbContext, configuration);
    }

    private string CreateModuleDirectory(string name)
    {
        var directory = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static CoreDbContext CreateDbContext(string databaseName)
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;
        return new CoreDbContext(options, new PostgreSqlNamingStrategy());
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            // Format without the exception so the assertion inspects only the
            // message and its structured values, not stack traces.
            Messages.Add(formatter(state, null));
        }
    }
}
