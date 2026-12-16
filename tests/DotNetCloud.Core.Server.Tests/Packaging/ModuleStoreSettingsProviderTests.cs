using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Settings;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.ModulePackaging;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Core.Server.Tests.Packaging;

/// <summary>
/// Tests for the fixed module store URL: the provider always uses the official index URL, a
/// previously stored <c>dotnetcloud.core</c>/<c>ModuleStoreIndexUrl</c> row never takes effect, and
/// the store client resolves that fixed source.
/// </summary>
[TestClass]
public class ModuleStoreSettingsProviderTests
{
    private const string OfficialUrl = SystemSettingKeys.ModuleStoreIndexUrlDefault;
    private const string ConfiguredUrl = "https://configured.test/index/v1/index.json";
    private const string AdminUrl = "https://admin.test/index/v1/index.json";

    private TestDbContextFactory _dbFactory = null!;

    [TestInitialize]
    public void Setup()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"ModuleStoreSettings_{Guid.CreateVersion7():N}")
            .Options;

        _dbFactory = new TestDbContextFactory(options);
    }

    private static ModuleStoreSettingsProvider CreateProvider() => new();

    private async Task SetAdminUrlAsync(string value)
    {
        await using var db = _dbFactory.CreateDbContext();

        var existing = await db.SystemSettings
            .AsTracking()
            .FirstOrDefaultAsync(setting => setting.Module == SystemSettingKeys.CoreModule
                && setting.Key == SystemSettingKeys.ModuleStoreIndexUrl);

        if (existing is null)
        {
            db.SystemSettings.Add(new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.ModuleStoreIndexUrl,
                Value = value,
                UpdatedAt = DateTime.UtcNow,
            });
        }
        else
        {
            existing.Value = value;
            existing.UpdatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
    }

    private static ModuleStoreOptions ConfiguredOptions() =>
        new() { IndexUrl = ConfiguredUrl };

    [TestMethod]
    public async Task GetEffectiveOptionsAsync_NoAdminRow_UsesOfficialIndexUrl()
    {
        var effective = await CreateProvider().GetEffectiveOptionsAsync(ConfiguredOptions());

        Assert.AreEqual(OfficialUrl, effective.IndexUrl);
    }

    [TestMethod]
    public async Task GetEffectiveOptionsAsync_PreviouslyStoredAdminRow_IsIgnoredAndOfficialUrlUsed()
    {
        await SetAdminUrlAsync(AdminUrl);

        var effective = await CreateProvider().GetEffectiveOptionsAsync(ConfiguredOptions());

        Assert.AreEqual(OfficialUrl, effective.IndexUrl);
    }

    [TestMethod]
    public async Task GetEffectiveOptionsAsync_BlankAdminRow_UsesOfficialIndexUrl()
    {
        await SetAdminUrlAsync("   ");

        var effective = await CreateProvider().GetEffectiveOptionsAsync(ConfiguredOptions());

        Assert.AreEqual(OfficialUrl, effective.IndexUrl);
    }

    [TestMethod]
    public async Task GetEffectiveOptionsAsync_ConfiguredIndexUrl_IsReplacedByOfficialUrl()
    {
        var effective = await CreateProvider().GetEffectiveOptionsAsync(ConfiguredOptions());

        Assert.AreEqual(OfficialUrl, effective.IndexUrl);
    }

    [TestMethod]
    public async Task GetEffectiveOptionsAsync_FixedIndexUrl_DoesNotMutateConfiguredOptions()
    {
        var configured = ConfiguredOptions();

        var effective = await CreateProvider().GetEffectiveOptionsAsync(configured);

        Assert.AreEqual(OfficialUrl, effective.IndexUrl);
        Assert.AreEqual(ConfiguredUrl, configured.IndexUrl);
    }

    [TestMethod]
    public async Task ConfiguredModuleStoreService_StoredRowChange_KeepsOfficialSource()
    {
        var provider = CreateProvider();
        var service = new ConfiguredModuleStoreService(
            options => new RecordingStore(options.IndexUrl ?? options.LocalFeedPath ?? "local"),
            provider,
            ConfiguredOptions());

        Assert.AreEqual(OfficialUrl, service.SourceId);
        await service.ListPackagesAsync();
        Assert.AreEqual(OfficialUrl, service.SourceId);

        await SetAdminUrlAsync(AdminUrl);
        await service.ListPackagesAsync();

        Assert.AreEqual(OfficialUrl, service.SourceId);
        Assert.AreEqual(ModuleStoreSourceKind.RemoteIndex, service.SourceKind);
    }

    [TestMethod]
    public async Task ConfiguredModuleStoreService_SameSource_ReusesTheClient()
    {
        var builds = 0;
        var provider = CreateProvider();
        var service = new ConfiguredModuleStoreService(
            options =>
            {
                builds++;
                return new RecordingStore(options.IndexUrl ?? "local");
            },
            provider,
            ConfiguredOptions());

        await service.ListPackagesAsync();
        await service.ResolveAsync("org.example");

        Assert.AreEqual(1, builds, "An unchanged source must not rebuild the store client (index caches stay warm).");
    }

    private sealed class RecordingStore : IModuleStoreService
    {
        private readonly string _id;

        public RecordingStore(string id) => _id = id;

        public string SourceId => _id;

        public ModuleStoreSourceKind SourceKind =>
            _id.StartsWith("https:", StringComparison.Ordinal)
                ? ModuleStoreSourceKind.RemoteIndex
                : ModuleStoreSourceKind.LocalFeed;

        public Task<IReadOnlyList<ModuleStorePackage>> ListPackagesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ModuleStorePackage>>([]);

        public Task<ModuleStoreResolution?> ResolveAsync(
            string moduleId,
            string? version = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ModuleStoreResolution?>(null);

        public Task<ModuleStorePublisherRegistry?> GetPublisherRegistryAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ModuleStorePublisherRegistry?>(null);
    }

    private sealed class TestDbContextFactory : IDbContextFactory
    {
        private readonly DbContextOptions<CoreDbContext> _options;
        private readonly PostgreSqlNamingStrategy _namingStrategy = new();

        public TestDbContextFactory(DbContextOptions<CoreDbContext> options) => _options = options;

        public CoreDbContext CreateDbContext() => new(_options, _namingStrategy);

        public DatabaseProvider Provider => DatabaseProvider.PostgreSQL;

        public ITableNamingStrategy NamingStrategy => _namingStrategy;
    }
}
