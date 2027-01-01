using DotNetCloud.Admin.Operations;
using DotNetCloud.Core.Admin;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.CLI.Tests;

/// <summary>
/// Pins the write path behind <c>module start|stop|restart</c>, which runs through the shared
/// <see cref="AdminOperationsService"/> (the same code the AI assistant's admin tool uses).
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
        var service = CreateService(provider);

        var restart = await service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleRestart, ModuleId));
        Assert.IsTrue(restart.Success, restart.ErrorMessage);

        // A separate scope and context: reading through the writing context could return the tracked
        // instance and hide a save that never reached the database.
        Assert.AreEqual(ModuleInstallStatus.RestartPending, await ReadStatusAsync(provider));

        var start = await service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleStart, ModuleId));
        Assert.IsTrue(start.Success, start.ErrorMessage);

        Assert.AreEqual(
            ModuleInstallStatus.Enabled,
            await ReadStatusAsync(provider),
            "the status must be persisted, not just applied to a detached entity");
    }

    [TestMethod]
    public async Task SettingAStatusForAnUnknownModuleReportsThatNothingWasWritten()
    {
        using var provider = CreateProvider();

        var result = await CreateService(provider).ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleStart, "absent.module"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(
            AdminOperationResult.NotFound,
            result.ErrorCode,
            "a missing row must be reported so the command can say the module was not found");
    }

    private static AdminOperationsService CreateService(ServiceProvider provider)
        => new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AdminOperationsService>.Instance);

    private static async Task<string> ReadStatusAsync(ServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        return await db.InstalledModules
            .Where(m => m.ModuleId == ModuleId)
            .Select(m => m.Status)
            .SingleAsync();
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
