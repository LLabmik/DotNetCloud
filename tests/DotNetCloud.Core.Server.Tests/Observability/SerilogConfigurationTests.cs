using DotNetCloud.Core.ServiceDefaults.Logging;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Events;

namespace DotNetCloud.Core.Server.Tests.Observability;

[TestClass]
[DoNotParallelize]
public class SerilogConfigurationTests
{
    [TestMethod]
    public void SerilogOptions_Defaults_AreCorrect()
    {
        var options = new SerilogOptions();

        Assert.AreEqual(LogEventLevel.Information, options.ConsoleMinimumLevel);
        Assert.AreEqual(LogEventLevel.Warning, options.FileMinimumLevel);
        Assert.AreEqual("logs/dotnetcloud-.log", options.FilePath);
        Assert.IsTrue(options.RollingDaily);
        Assert.AreEqual(31, options.RetainedFileCountLimit);
        Assert.AreEqual(100 * 1024 * 1024, options.FileSizeLimitBytes);
        Assert.IsTrue(options.UseStructuredFormat);
    }

    [TestMethod]
    public void ConfigureSerilog_Production_WritesInformationToFileSink()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "dnc-serilog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var options = new SerilogOptions
            {
                FilePath = Path.Combine(tempRoot, "dotnetcloud-.log"),
                FileMinimumLevel = LogEventLevel.Information,
                RollingDaily = false,
                UseStructuredFormat = true
            };
            var configuration = new LoggerConfiguration();
            SerilogConfigurationExtensions.ConfigureSerilog(configuration, new FakeHostEnvironment("Production"), options);
            using (var logger = configuration.CreateLogger())
            {
                logger.Information("file sink probe");
            }

            var files = Directory.GetFiles(tempRoot);
            Assert.AreEqual(1, files.Length);
            Assert.IsTrue(File.ReadAllText(files[0]).Contains("file sink probe"));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "DotNetCloud.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [TestMethod]
    public void ApplyLogDirectoryOverride_WhenEnvSet_RedirectsRelativePaths()
    {
        var previous = Environment.GetEnvironmentVariable("DOTNETCLOUD_LOG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("DOTNETCLOUD_LOG_DIR", "/var/log/dotnetcloud");
            var options = new SerilogOptions();
            SerilogConfigurationExtensions.ApplyLogDirectoryOverride(options);

            Assert.AreEqual(Path.Combine("/var/log/dotnetcloud", "dotnetcloud-.log"), options.FilePath);
            Assert.AreEqual(Path.Combine("/var/log/dotnetcloud", "audit-sync-.log"), options.AuditFilePath);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOTNETCLOUD_LOG_DIR", previous);
        }
    }

    [TestMethod]
    public void ApplyLogDirectoryOverride_WhenEnvUnset_KeepsDefaults()
    {
        var previous = Environment.GetEnvironmentVariable("DOTNETCLOUD_LOG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("DOTNETCLOUD_LOG_DIR", null);
            var options = new SerilogOptions();
            SerilogConfigurationExtensions.ApplyLogDirectoryOverride(options);

            Assert.AreEqual("logs/dotnetcloud-.log", options.FilePath);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOTNETCLOUD_LOG_DIR", previous);
        }
    }

    [TestMethod]
    public void SerilogOptions_ExcludedModules_DefaultsToEmpty()
    {
        var options = new SerilogOptions();

        Assert.IsNotNull(options.ExcludedModules);
        Assert.AreEqual(0, options.ExcludedModules.Count);
    }

    [TestMethod]
    public void SerilogOptions_ModuleLogLevels_DefaultsToEmpty()
    {
        var options = new SerilogOptions();

        Assert.IsNotNull(options.ModuleLogLevels);
        Assert.AreEqual(0, options.ModuleLogLevels.Count);
    }

    [TestMethod]
    public void SerilogOptions_ConsoleMinimumLevel_CanBeSet()
    {
        var options = new SerilogOptions { ConsoleMinimumLevel = LogEventLevel.Debug };

        Assert.AreEqual(LogEventLevel.Debug, options.ConsoleMinimumLevel);
    }

    [TestMethod]
    public void SerilogOptions_FileMinimumLevel_CanBeSet()
    {
        var options = new SerilogOptions { FileMinimumLevel = LogEventLevel.Error };

        Assert.AreEqual(LogEventLevel.Error, options.FileMinimumLevel);
    }

    [TestMethod]
    public void SerilogOptions_FilePath_CanBeCustomized()
    {
        var options = new SerilogOptions { FilePath = "custom/path/app-.log" };

        Assert.AreEqual("custom/path/app-.log", options.FilePath);
    }

    [TestMethod]
    public void SerilogOptions_RetainedFileCountLimit_CanBeCustomized()
    {
        var options = new SerilogOptions { RetainedFileCountLimit = 7 };

        Assert.AreEqual(7, options.RetainedFileCountLimit);
    }

    [TestMethod]
    public void SerilogOptions_FileSizeLimitBytes_CanBeNull()
    {
        var options = new SerilogOptions { FileSizeLimitBytes = null };

        Assert.IsNull(options.FileSizeLimitBytes);
    }

    [TestMethod]
    public void SerilogOptions_RollingDaily_CanBeDisabled()
    {
        var options = new SerilogOptions { RollingDaily = false };

        Assert.IsFalse(options.RollingDaily);
    }

    [TestMethod]
    public void SerilogOptions_ModuleLogLevels_CanBePopulated()
    {
        var options = new SerilogOptions();
        options.ModuleLogLevels["DotNetCloud.Files"] = LogEventLevel.Debug;
        options.ModuleLogLevels["DotNetCloud.Chat"] = LogEventLevel.Warning;

        Assert.AreEqual(2, options.ModuleLogLevels.Count);
        Assert.AreEqual(LogEventLevel.Debug, options.ModuleLogLevels["DotNetCloud.Files"]);
        Assert.AreEqual(LogEventLevel.Warning, options.ModuleLogLevels["DotNetCloud.Chat"]);
    }

    [TestMethod]
    public void SerilogOptions_ExcludedModules_CanBePopulated()
    {
        var options = new SerilogOptions();
        options.ExcludedModules.Add("DotNetCloud.Debug");

        Assert.AreEqual(1, options.ExcludedModules.Count);
        Assert.IsTrue(options.ExcludedModules.Contains("DotNetCloud.Debug"));
    }
}
