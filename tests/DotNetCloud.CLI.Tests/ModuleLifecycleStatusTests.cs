using DotNetCloud.CLI.Commands;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.CLI.Tests;

/// <summary>
/// Pins the write path behind <c>module start|stop|restart</c>.
/// </summary>
/// <remarks>
/// <see cref="CoreDbContext"/> sets <c>QueryTrackingBehavior.NoTracking</c> globally. With an untracked
/// load, those commands mutated a detached entity, saved nothing, and still printed success - verified
/// against the database before the fix, where the status column never moved. The context here is built
/// with the same no-tracking default, so a future refactor that drops the tracking call fails this test
/// instead of silently disabling the commands again.
/// </remarks>
[TestClass]
public class ModuleLifecycleStatusTests
{
    private const string ModuleId = "dotnetcloud.probe";

    [TestMethod]
    public async Task SettingAStatusPersistsEvenThoughTheContextDoesNotTrackByDefault()
    {
        using var provider = CreateProvider();
        await SeedAsync(provider);

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            Assert.IsTrue(
                await ModuleCommands.TrySetLifecycleStatusAsync(
                    db, ModuleId, ModuleInstallStatus.RestartPending),
                "the module row exists, so the write must report success");
        }

        // A separate scope and context: reading through the writing context could return the tracked
        // instance and hide a save that never reached the database.
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var status = await db.InstalledModules
                .Where(m => m.ModuleId == ModuleId)
                .Select(m => m.Status)
                .SingleAsync();

            Assert.AreEqual(
                ModuleInstallStatus.RestartPending,
                status,
                "the status must be persisted, not just applied to a detached entity");
        }
    }

    [TestMethod]
    public async Task SettingAStatusForAnUnknownModuleReportsThatNothingWasWritten()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        Assert.IsFalse(
            await ModuleCommands.TrySetLifecycleStatusAsync(
                db, "absent.module", ModuleInstallStatus.Enabled),
            "a missing row must be reported so the command can say the module was not found");
    }

    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();

        // Both factors matter: the root and the name are fixed outside the options callback, which
        // AddDbContext runs once per context, and the tracking behaviour mirrors production.
        var databaseName = $"cli-lifecycle-{Guid.NewGuid():N}";
        var root = new InMemoryDatabaseRoot();

        services.AddSingleton<ITableNamingStrategy>(new PostgreSqlNamingStrategy());
        services.AddDbContext<CoreDbContext>(options => options
            .UseInMemoryDatabase(databaseName, root)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

        return services.BuildServiceProvider();
    }

    private static async Task SeedAsync(ServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        db.InstalledModules.Add(new InstalledModule
        {
            ModuleId = ModuleId,
            Status = ModuleInstallStatus.Enabled,
        });

        await db.SaveChangesAsync();
    }
}
