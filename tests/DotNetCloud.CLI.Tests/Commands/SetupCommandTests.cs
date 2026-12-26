using DotNetCloud.CLI.Commands;
using DotNetCloud.CLI.Infrastructure;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Entities.Settings;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.CLI.Tests.Commands;

[TestClass]
public class SetupCommandTests
{
    [TestMethod]
    public void MaskConnectionString_EmptyString_ReturnsNotSet()
    {
        var result = SetupCommand.MaskConnectionString("");
        Assert.AreEqual("(not set)", result);
    }

    [TestMethod]
    public void MaskConnectionString_NullString_ReturnsNotSet()
    {
        var result = SetupCommand.MaskConnectionString(null!);
        Assert.AreEqual("(not set)", result);
    }

    [TestMethod]
    public void MaskConnectionString_WhitespaceString_ReturnsNotSet()
    {
        var result = SetupCommand.MaskConnectionString("   ");
        Assert.AreEqual("(not set)", result);
    }

    [TestMethod]
    public void MaskConnectionString_PostgreSql_MasksPassword()
    {
        var connStr = "Host=localhost;Database=dotnetcloud;Username=postgres;Password=secret123";
        var result = SetupCommand.MaskConnectionString(connStr);

        Assert.IsTrue(result.Contains("Host=localhost"));
        Assert.IsTrue(result.Contains("Database=dotnetcloud"));
        Assert.IsTrue(result.Contains("Username=postgres"));
        Assert.IsTrue(result.Contains("Password=****"));
        Assert.IsFalse(result.Contains("secret123"));
    }

    [TestMethod]
    public void MaskConnectionString_SqlServer_MasksPassword()
    {
        var connStr = "Server=localhost;Database=dotnetcloud;User=sa;Pwd=MyP@ssw0rd";
        var result = SetupCommand.MaskConnectionString(connStr);

        Assert.IsTrue(result.Contains("Server=localhost"));
        Assert.IsTrue(result.Contains("Database=dotnetcloud"));
        Assert.IsTrue(result.Contains("Pwd=****"));
        Assert.IsFalse(result.Contains("MyP@ssw0rd"));
    }

    [TestMethod]
    public void MaskConnectionString_NoPassword_ReturnsUnchanged()
    {
        var connStr = "Server=localhost;Database=dotnetcloud;Trusted_Connection=True";
        var result = SetupCommand.MaskConnectionString(connStr);

        Assert.AreEqual(connStr, result);
    }

    [TestMethod]
    public void MaskConnectionString_PreservesOtherFields()
    {
        var connStr = "Host=db.example.com;Port=5432;Database=dotnetcloud;Username=admin;Password=s3cret;SslMode=Require";
        var result = SetupCommand.MaskConnectionString(connStr);

        Assert.IsTrue(result.Contains("Host=db.example.com"));
        Assert.IsTrue(result.Contains("Port=5432"));
        Assert.IsTrue(result.Contains("SslMode=Require"));
        Assert.IsTrue(result.Contains("Password=****"));
        Assert.IsFalse(result.Contains("s3cret"));
    }

    [TestMethod]
    public void Create_ReturnsCommandNamedSetup()
    {
        var command = SetupCommand.Create();
        Assert.AreEqual("setup", command.Name);
    }

    [TestMethod]
    public void Create_HasDescription()
    {
        var command = SetupCommand.Create();
        Assert.IsFalse(string.IsNullOrWhiteSpace(command.Description));
    }

    [TestMethod]
    public void Create_HasBeginnerOption()
    {
        var command = SetupCommand.Create();
        var option = command.Options.FirstOrDefault(o => o.Name == "--beginner");

        Assert.IsNotNull(option, "Expected --beginner option");
    }

    [TestMethod]
    public void Create_HasMigrateOnlyOption()
    {
        var command = SetupCommand.Create();
        var option = command.Options.FirstOrDefault(o => o.Name == "--migrate-only");

        Assert.IsNotNull(option, "Expected --migrate-only option");
    }

    [TestMethod]
    public void Create_HasDemoOptions()
    {
        var command = SetupCommand.Create();

        foreach (var name in new[] { "--demo", "--public-domain", "--internal-host", "--trusted-proxy" })
        {
            Assert.IsNotNull(
                command.Options.FirstOrDefault(o => o.Name == name),
                $"Expected {name} option");
        }
    }

    [TestMethod]
    public void ApplyDemoPreset_ConfiguresTlsReverseProxyAndModules()
    {
        var config = new CliConfig();

        SetupCommand.ApplyDemoPreset(
            config,
            "demo.example.com",
            "cloud.internal.example",
            ["192.0.2.10"]);

        Assert.IsTrue(config.EnableHttps);
        Assert.AreEqual(5080, config.HttpPort);
        Assert.AreEqual(5443, config.HttpsPort);
        Assert.IsFalse(config.UseLetsEncrypt);
        Assert.IsTrue(config.UseSelfSignedTls);
        Assert.AreEqual("cloud.internal.example", config.SelfSignedTlsHost);
        Assert.AreEqual("demo.example.com", config.LetsEncryptDomain);
        Assert.IsFalse(string.IsNullOrWhiteSpace(config.TlsCertificatePath));
        CollectionAssert.AreEqual(new[] { "192.0.2.10" }, config.ReverseProxy.KnownProxies);
        Assert.AreEqual("BuiltIn", config.CollaboraMode);
    }

    [TestMethod]
    public void ApplyDemoPreset_EnablesAllOptionalModulesExceptEmailAndAi()
    {
        var config = new CliConfig();

        SetupCommand.ApplyDemoPreset(
            config,
            "demo.example.com",
            "cloud.internal.example",
            ["192.0.2.10"]);

        foreach (var required in DotNetCloud.Core.Modules.RequiredModules.ModuleIds)
        {
            Assert.IsTrue(config.EnabledModules.Contains(required), $"Missing required module {required}");
        }

        Assert.IsTrue(config.EnabledModules.Contains("dotnetcloud.tracks"));
        Assert.IsTrue(config.EnabledModules.Contains("dotnetcloud.music"));
        Assert.IsTrue(config.EnabledModules.Contains("dotnetcloud.photos"));
        Assert.IsTrue(config.EnabledModules.Contains("dotnetcloud.video"));
        Assert.IsTrue(config.EnabledModules.Contains("dotnetcloud.bookmarks"));
        Assert.IsFalse(config.EnabledModules.Contains("dotnetcloud.email"));
        Assert.IsFalse(config.EnabledModules.Contains("dotnetcloud.ai"));
    }

    [TestMethod]
    public void ApplyDemoPreset_IgnoresMalformedTrustedProxies()
    {
        var config = new CliConfig();

        SetupCommand.ApplyDemoPreset(
            config,
            "demo.example.com",
            "cloud.internal.example",
            ["192.0.2.10", "not-an-ip", "192.0.2.10"]);

        CollectionAssert.AreEqual(new[] { "192.0.2.10" }, config.ReverseProxy.KnownProxies);
    }

    [TestMethod]
    public async Task TryEnableDemoModeAsync_WhenSettingMissing_AddsEnabledSetting()
    {
        await using var db = CreateInMemoryContext();

        var error = await SetupCommand.TryEnableDemoModeAsync(db);

        Assert.IsNull(error);
        var setting = await db.SystemSettings.SingleAsync(s =>
            s.Module == SystemSettingKeys.CoreModule &&
            s.Key == SystemSettingKeys.DemoModeEnabled);
        Assert.AreEqual("true", setting.Value);
    }

    [TestMethod]
    public async Task TryEnableDemoModeAsync_WhenClosedSystemActive_ReturnsErrorAndDoesNotEnable()
    {
        await using var db = CreateInMemoryContext();
        db.SystemSettings.Add(new SystemSetting
        {
            Module = SystemSettingKeys.CoreModule,
            Key = SystemSettingKeys.ClosedSystemEnabled,
            Value = "true"
        });
        await db.SaveChangesAsync();

        var error = await SetupCommand.TryEnableDemoModeAsync(db);

        Assert.IsNotNull(error);
        Assert.IsFalse(await db.SystemSettings.AnyAsync(s =>
            s.Module == SystemSettingKeys.CoreModule &&
            s.Key == SystemSettingKeys.DemoModeEnabled &&
            s.Value == "true"));
    }

    private static CoreDbContext CreateInMemoryContext() =>
        new(
            new DbContextOptionsBuilder<CoreDbContext>()
                .UseInMemoryDatabase($"SetupCommandTests_{Guid.NewGuid():N}")
                .Options,
            new PostgreSqlNamingStrategy());

    [TestMethod]
    public void HasExistingCertificate_NullPath_ReturnsFalse()
    {
        var config = new CliConfig { TlsCertificatePath = null };

        Assert.IsFalse(SetupCommand.HasExistingCertificate(config));
    }

    [TestMethod]
    public void HasExistingCertificate_WhitespacePath_ReturnsFalse()
    {
        var config = new CliConfig { TlsCertificatePath = "   " };

        Assert.IsFalse(SetupCommand.HasExistingCertificate(config));
    }

    [TestMethod]
    public void HasExistingCertificate_MissingFile_ReturnsFalse()
    {
        var config = new CliConfig { TlsCertificatePath = "/nonexistent/dotnetcloud-cert.pfx" };

        Assert.IsFalse(SetupCommand.HasExistingCertificate(config));
    }

    [TestMethod]
    public void HasExistingCertificate_ExistingFile_ReturnsTrue()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dotnetcloud-test-{Guid.NewGuid():N}.pfx");
        File.WriteAllText(path, "test");

        try
        {
            var config = new CliConfig { TlsCertificatePath = path };

            Assert.IsTrue(SetupCommand.HasExistingCertificate(config));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void OptionalModules_ExcludesAllRequiredModules()
    {
        var required = DotNetCloud.Core.Modules.RequiredModules.ModuleIds;

        foreach (var moduleId in SetupCommand.OptionalModules)
        {
            Assert.IsFalse(required.Contains(moduleId), $"{moduleId} is required but listed as optional");
        }
    }

    [TestMethod]
    public void OptionalModules_ContainsExpectedSet()
    {
        CollectionAssert.AreEquivalent(
            new[]
            {
                "dotnetcloud.tracks",
                "dotnetcloud.music",
                "dotnetcloud.photos",
                "dotnetcloud.video",
                "dotnetcloud.bookmarks",
                "dotnetcloud.email",
                "dotnetcloud.ai"
            },
            SetupCommand.OptionalModules);
    }

    [TestMethod]
    public void GenerateWopiTokenSigningKey_ReturnsBase64Key()
    {
        var key = SetupCommand.GenerateWopiTokenSigningKey();

        Assert.IsNotNull(key);
        var decoded = Convert.FromBase64String(key);
        Assert.AreEqual(32, decoded.Length);
    }

    [TestMethod]
    public void GenerateWopiTokenSigningKey_TwoCalls_Differ()
    {
        var first = SetupCommand.GenerateWopiTokenSigningKey();
        var second = SetupCommand.GenerateWopiTokenSigningKey();

        Assert.AreNotEqual(first, second);
    }

    [TestMethod]
    public async Task VerifyDatabaseConnectionAsync_UnreachableDatabase_ReturnsFalse()
    {
        // Reserve an ephemeral loopback port then release it so nothing is
        // listening. A real connection attempt must fail — this guards the
        // regression where verification returned true without ever opening a
        // connection, which let the wizard skip database auto-creation and
        // crash-loop the server on first start (28P01/3D000).
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var config = new CliConfig
        {
            DatabaseProvider = "PostgreSQL",
            ConnectionString = $"Host=127.0.0.1;Port={port};Database=dotnetcloud;Username=dotnetcloud;Password=not-the-password;Timeout=3"
        };

        var result = await SetupCommand.VerifyDatabaseConnectionAsync(config);

        Assert.IsFalse(result, "Verification must fail when the database cannot be reached.");
    }

    [TestMethod]
    public async Task VerifyDatabaseConnectionAsync_EmptyConnectionString_ReturnsFalse()
    {
        var config = new CliConfig { DatabaseProvider = "PostgreSQL" };

        var result = await SetupCommand.VerifyDatabaseConnectionAsync(config);

        Assert.IsFalse(result, "Verification must fail when no connection string is configured.");
    }

    [TestMethod]
    public async Task ApplyModuleSelectionToRegistryAsync_UnselectedOptionalModule_KeepsItsStatus()
    {
        // The selection is additive: an optional module the admin enabled after setup must not be
        // disabled again by the next `dotnetcloud migrate` (deploy) selection sync.
        var dbName = $"SetupCommandTests_{Guid.NewGuid():N}";

        await using (var seed = CreateNoTrackingContext(dbName))
        {
            seed.InstalledModules.AddRange(
                new InstalledModule
                {
                    ModuleId = "dotnetcloud.ai",
                    Version = "1.0.0",
                    Status = ModuleInstallStatus.Enabled,
                    InstalledAt = DateTime.UtcNow,
                },
                new InstalledModule
                {
                    ModuleId = "dotnetcloud.files",
                    Version = "1.0.0",
                    Status = ModuleInstallStatus.Enabled,
                    InstalledAt = DateTime.UtcNow,
                    IsRequired = true,
                });
            await seed.SaveChangesAsync();
        }

        await using (var sync = CreateNoTrackingContext(dbName))
        {
            var changes = await SetupCommand.ApplyModuleSelectionToRegistryAsync(
                sync,
                ["dotnetcloud.files"]);

            Assert.AreEqual(0, changes, "Nothing should change when the selected modules are already enabled.");
        }

        await using var verify = CreateNoTrackingContext(dbName);
        var ai = await verify.InstalledModules.SingleAsync(m => m.ModuleId == "dotnetcloud.ai");
        var files = await verify.InstalledModules.SingleAsync(m => m.ModuleId == "dotnetcloud.files");

        Assert.AreEqual(ModuleInstallStatus.Enabled, ai.Status,
            "An unselected module enabled by the operator must stay enabled.");
        Assert.AreEqual(ModuleInstallStatus.Enabled, files.Status);
    }

    [TestMethod]
    public async Task ApplyModuleSelectionToRegistryAsync_UnselectedDisabledModule_StaysDisabled()
    {
        var dbName = $"SetupCommandTests_{Guid.NewGuid():N}";

        await using (var seed = CreateNoTrackingContext(dbName))
        {
            seed.InstalledModules.Add(new InstalledModule
            {
                ModuleId = "dotnetcloud.email",
                Version = "1.0.0",
                Status = ModuleInstallStatus.Disabled,
                InstalledAt = DateTime.UtcNow,
            });
            await seed.SaveChangesAsync();
        }

        await using (var sync = CreateNoTrackingContext(dbName))
        {
            var changes = await SetupCommand.ApplyModuleSelectionToRegistryAsync(
                sync,
                ["dotnetcloud.files"]);

            Assert.AreEqual(1, changes, "Only the missing selected module should be added.");
        }

        await using var verify = CreateNoTrackingContext(dbName);
        var email = await verify.InstalledModules.SingleAsync(m => m.ModuleId == "dotnetcloud.email");

        Assert.AreEqual(ModuleInstallStatus.Disabled, email.Status);
    }

    [TestMethod]
    public async Task ApplyModuleSelectionToRegistryAsync_SelectedDisabledModule_IsEnabled()
    {
        var dbName = $"SetupCommandTests_{Guid.NewGuid():N}";

        await using (var seed = CreateNoTrackingContext(dbName))
        {
            seed.InstalledModules.Add(new InstalledModule
            {
                ModuleId = "dotnetcloud.music",
                Version = "1.0.0",
                Status = ModuleInstallStatus.Disabled,
                InstalledAt = DateTime.UtcNow,
            });
            await seed.SaveChangesAsync();
        }

        await using (var sync = CreateNoTrackingContext(dbName))
        {
            var changes = await SetupCommand.ApplyModuleSelectionToRegistryAsync(
                sync,
                ["dotnetcloud.music"]);

            Assert.AreEqual(1, changes);
        }

        await using var verify = CreateNoTrackingContext(dbName);
        var music = await verify.InstalledModules.SingleAsync(m => m.ModuleId == "dotnetcloud.music");

        Assert.AreEqual(ModuleInstallStatus.Enabled, music.Status);
    }

    [TestMethod]
    public async Task ApplyModuleSelectionToRegistryAsync_SelectedModuleMissing_IsAddedEnabled()
    {
        var dbName = $"SetupCommandTests_{Guid.NewGuid():N}";

        await using (var sync = CreateNoTrackingContext(dbName))
        {
            var changes = await SetupCommand.ApplyModuleSelectionToRegistryAsync(
                sync,
                ["dotnetcloud.tracks"]);

            Assert.AreEqual(1, changes);
        }

        await using var verify = CreateNoTrackingContext(dbName);
        var row = await verify.InstalledModules.SingleAsync(m => m.ModuleId == "dotnetcloud.tracks");

        Assert.AreEqual(ModuleInstallStatus.Enabled, row.Status);
    }

    private static CoreDbContext CreateNoTrackingContext(string dbName) =>
        new(
            new DbContextOptionsBuilder<CoreDbContext>()
                .UseInMemoryDatabase(dbName)
                // Mirror production: CoreDbContext defaults to NoTracking, which silently dropped
                // the status updates before the sync used AsTracking().
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                .Options,
            new PostgreSqlNamingStrategy());
}
