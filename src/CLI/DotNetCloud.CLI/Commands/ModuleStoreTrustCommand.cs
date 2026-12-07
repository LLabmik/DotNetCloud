using System.CommandLine;
using DotNetCloud.CLI.Infrastructure;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.ModulePackaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.CLI.Commands;

/// <summary>
/// <c>module trust-check</c> and <c>module trust-list</c>: ask the configured module store which
/// publisher keys its signed registry approves.
/// </summary>
/// <remarks>
/// This is the interrogation path for self-hosted servers: the answer is only reported when the
/// registry's detached signature verifies against the store keys this server pins, so the verdict
/// cannot be forged by whatever serves the file.
/// </remarks>
internal static class ModuleStoreTrustCommand
{
    /// <summary>Creates the <c>trust-check</c> command.</summary>
    /// <returns>The configured command.</returns>
    public static Command CreateCheck()
    {
        var keyArg = new Argument<string>("key-id")
        {
            Description = "The signing key id to ask about (for example 'net-llabmik-2026')",
        };

        var command = new Command(
            "trust-check",
            "Ask the module store whether it approves a publisher signing key")
        {
            keyArg,
        };

        command.SetAction(parseResult => CheckAsync(parseResult.GetValue(keyArg)!));
        return command;
    }

    /// <summary>Creates the <c>trust-list</c> command.</summary>
    /// <returns>The configured command.</returns>
    public static Command CreateList()
    {
        var command = new Command(
            "trust-list",
            "List the publisher signing keys the module store currently approves");

        command.SetAction(_ => ListAsync());
        return command;
    }

    private static async Task<int> CheckAsync(string keyId)
    {
        keyId = keyId.Trim();
        if (keyId.Length == 0)
        {
            ConsoleOutput.WriteError("A key id is required.");
            return 1;
        }

        await using var provider = ServiceProviderFactory.CreateForPackageInstall();
        if (provider is null)
        {
            return 1;
        }

        var store = provider.GetRequiredService<IModuleStoreService>();
        var options = ReadConfiguredOptions();

        ConsoleOutput.WriteHeader("Store Trust Check");
        ConsoleOutput.WriteDetail("Key id", keyId);
        ConsoleOutput.WriteDetail("Store", store.SourceId);
        ConsoleOutput.WriteDetail(
            "Local pin",
            options.GetEffectiveTrustedKeys().ContainsKey(keyId)
                ? "yes (Modules:Store:TrustedKeys)"
                : "no");

        var registry = await GetRegistryAsync(store);
        if (registry is null)
        {
            ConsoleOutput.WriteWarning(
                "The store did not provide a signed publisher registry (not published, or it could not "
                + "be fetched and verified). No key is store-approved.");
            return 1;
        }

        ConsoleOutput.WriteDetail("Registry", $"generated {registry.GeneratedAt:u}");

        if (registry.IsKeyRevoked(keyId))
        {
            var reason = registry.GetRevocationReason(keyId);
            ConsoleOutput.WriteError(
                "REVOKED by the module store"
                + (string.IsNullOrWhiteSpace(reason) ? "." : $": {reason}"));
            return 1;
        }

        var approved = registry.FindApprovedKey(keyId, DateTimeOffset.UtcNow);
        if (approved is null)
        {
            ConsoleOutput.WriteWarning(
                "NOT APPROVED: the store does not list this key as a current publisher key.");
            return 1;
        }

        ConsoleOutput.WriteSuccess("APPROVED by the module store.");
        ConsoleOutput.WriteDetail(
            "Publisher",
            approved.PublisherName is null
                ? approved.PublisherId
                : $"{approved.PublisherId} ({approved.PublisherName})");
        ConsoleOutput.WriteDetail(
            "Standing",
            approved.PublisherOfficial
                ? "official"
                : approved.PublisherVerified
                    ? "verified publisher"
                    : "community (identity not verified by the store)");
        ConsoleOutput.WriteDetail("Valid from", approved.ValidFrom?.ToString("u") ?? "(not declared)");
        ConsoleOutput.WriteDetail("Fingerprint", approved.Fingerprint);

        return 0;
    }

    private static async Task<int> ListAsync()
    {
        await using var provider = ServiceProviderFactory.CreateForPackageInstall();
        if (provider is null)
        {
            return 1;
        }

        var store = provider.GetRequiredService<IModuleStoreService>();
        var registry = await GetRegistryAsync(store);

        if (registry is null)
        {
            ConsoleOutput.WriteWarning(
                "The store did not provide a signed publisher registry (not published, or it could not "
                + "be fetched and verified). No key is store-approved.");
            return 1;
        }

        ConsoleOutput.WriteHeader("Store Publisher Keys");
        ConsoleOutput.WriteDetail("Store", store.SourceId);
        ConsoleOutput.WriteDetail("Registry", $"generated {registry.GeneratedAt:u}");

        var now = DateTimeOffset.UtcNow;
        var rows = new List<string[]>();

        foreach (var publisher in registry.Publishers)
        {
            foreach (var key in publisher.Keys)
            {
                var status = key.RevokedAt is not null || registry.IsKeyRevoked(key.KeyId)
                    ? "revoked"
                    : registry.FindApprovedKey(key.KeyId, now) is not null
                        ? "approved"
                        : "not current";

                rows.Add(
                [
                    key.KeyId,
                    publisher.Id,
                    publisher.Official ? "official" : publisher.Verified ? "verified" : "community",
                    status,
                    key.ValidFrom?.ToString("yyyy-MM-dd") ?? "-",
                ]);
            }
        }

        if (rows.Count == 0)
        {
            ConsoleOutput.WriteInfo("The registry lists no publisher keys.");
            return 0;
        }

        ConsoleOutput.WriteTable(["Key id", "Publisher", "Standing", "Status", "Valid from"], rows);
        return 0;
    }

    private static async Task<ModuleStorePublisherRegistry?> GetRegistryAsync(IModuleStoreService store)
    {
        try
        {
            return await store.GetPublisherRegistryAsync();
        }
        catch (Exception ex) when (ex is ModulePackageException or HttpRequestException or IOException
                                       or UnauthorizedAccessException)
        {
            ConsoleOutput.WriteError(ex.Message);
            return null;
        }
    }

    private static ModuleStoreOptions ReadConfiguredOptions()
    {
        try
        {
            var configuration = ServiceProviderFactory.BuildCliConfiguration();
            return configuration.GetSection(ModuleStoreOptions.SectionName).Get<ModuleStoreOptions>()
                   ?? new ModuleStoreOptions();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ConsoleOutput.WriteWarning(
                $"Could not read the configured trust keys ({ex.Message}); reporting the store verdict only.");
            return new ModuleStoreOptions();
        }
    }
}
