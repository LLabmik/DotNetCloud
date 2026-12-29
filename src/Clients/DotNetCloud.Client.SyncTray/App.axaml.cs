using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DotNetCloud.Client.Core;
using DotNetCloud.Client.Core.Api;
using DotNetCloud.Client.Core.Auth;
using DotNetCloud.Client.Core.Platform.Linux;
using DotNetCloud.Client.Core.SelectiveSync;
using DotNetCloud.Client.Core.Services;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.SyncIgnore;
using DotNetCloud.Client.SyncTray.Notifications;
using DotNetCloud.Client.SyncTray.Services;
using DotNetCloud.Client.SyncTray.Startup;
using DotNetCloud.Client.SyncTray.ViewModels;
using DotNetCloud.Client.SyncTray.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace DotNetCloud.Client.SyncTray;

/// <summary>
/// Root Avalonia Application.  Initialises DI, starts the sync context manager,
/// and hosts the system-tray icon for the lifetime of the process.
/// </summary>
public partial class App : Application
{
    private IServiceProvider? _services;
    private TrayIconManager? _trayIconManager;
    private ISyncContextManager? _syncManager;
    private UpdateCheckBackgroundService? _updateChecker;
    private UpdateDownloadBackgroundService? _updateDownloader;
    private SyncResumeService? _resumeService;
    private CancellationTokenSource? _cts;
    private int _shutdownRequested;
    private int _cleanupDone;
    private ILogger<App>? _logger;

    // Must be kept alive for the lifetime of the process — GC kills the handlers otherwise.
    private readonly List<PosixSignalRegistration> _signalRegistrations = [];

    /// <inheritdoc/>
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc/>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _services = BuildServices();
            _cts = new CancellationTokenSource();

            var logger = _services.GetRequiredService<ILogger<App>>();
            logger.LogInformation("DotNetCloud SyncTray starting...");

            var startupManager = _services.GetRequiredService<IDesktopStartupManager>();
            startupManager.TryEnsureApplicationLauncher();

            _syncManager = _services.GetRequiredService<ISyncContextManager>();
            _trayIconManager = _services.GetRequiredService<TrayIconManager>();

            _logger = logger;
            _syncManager.SizeLimitDecisionRequested += OnSizeLimitDecisionRequested;

            _trayIconManager.Initialize();
            logger.LogInformation("Tray icon manager initialized");

            // Start background update checker.
            _updateChecker = _services.GetRequiredService<UpdateCheckBackgroundService>();
            var trayViewModel = _services.GetRequiredService<TrayViewModel>();
            _updateChecker.UpdateAvailable += trayViewModel.OnUpdateAvailable;
            _updateChecker.Start();

            // Start background update downloader (opt-in via settings).
            _updateDownloader = _services.GetRequiredService<UpdateDownloadBackgroundService>();
            _updateDownloader.Start();

            // Start the sleep/resume monitor so sync catches up after the machine wakes.
            _resumeService = _services.GetRequiredService<SyncResumeService>();
            _resumeService.Start();

            // Load persisted sync contexts and start engines. Run off the UI thread: every await
            // inside would otherwise post its continuation back to the dispatcher, and OnExit
            // blocks the UI thread while it waits for cleanup — a deadlock that left the Cloud
            // Filter sync root registered on Quit. The one step that must touch the UI already
            // marshals through Dispatcher.UIThread.InvokeAsync.
            _ = Task.Run(() => StartSyncManagerAsync(logger, _cts.Token));

            desktop.Exit += OnExit;

            // Handle POSIX signals so the process shuts down cleanly
            // when the desktop session ends (logout / shutdown).
            RegisterPosixShutdownSignals(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    // ── DI composition ────────────────────────────────────────────────────

    private static IServiceProvider BuildServices()
    {
        var services = new ServiceCollection();

        // Configure Serilog for console + file logging.
        var logDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DotNetCloud", "logs");
        Directory.CreateDirectory(logDir);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("System.Net.Http.HttpClient", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.Console()
            .WriteTo.File(
                Path.Combine(logDir, "sync-tray.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        services.AddLogging(b => b.AddSerilog(Log.Logger));

        // HTTP client factory for OAuth2 flows.
        services.AddHttpClient();
        services.AddHttpClient<IOAuth2Service, OAuth2Service>()
            .ConfigurePrimaryHttpMessageHandler(OAuthHttpClientHandlerFactory.CreateHandler);

        // Core view-models.
        services.AddSingleton<TrayViewModel>();
        services.AddSingleton<SettingsViewModel>();

        // Sync ignore parser (used by settings UI).
        services.AddTransient<ISyncIgnoreParser, SyncIgnoreParser>();

        // Selective sync configuration.
        services.AddSingleton<ISelectiveSyncConfig, SelectiveSyncConfig>();

        // Sync context manager (replaces the former SyncService process).
        services.AddSyncContextManager();

        // Core client services: API client, token store, chunked transfer, virtual file
        // system (VirtualFileSettings, IVirtualFileProviderFactory, LruCacheManager),
        // and other shared infrastructure.
        var coreDataRoot = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_ROOT")
            ?? (OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DotNetCloud", "Sync")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "DotNetCloud", "Sync"));
        services.AddDotNetCloudClientCore(coreDataRoot);

        // Startup integration for Linux XDG autostart.
        services.AddSingleton<IDesktopStartupManager, DesktopStartupManager>();

        // Chat real-time client used by tray unread badge features.
        services.AddSingleton<IChatSignalRClient, NoOpChatSignalRClient>();

        // Chat API client used by the quick-reply window.
        services.AddSingleton<IChatApiClient, NoOpChatApiClient>();

        // Tray icon manager.
        services.AddSingleton<TrayIconManager>();

        // Platform-specific notification service.
        services.AddSingleton<INotificationService>(static sp =>
            NotificationServiceFactory.Create(sp.GetRequiredService<ILogger<INotificationService>>()));

        // Update service (checks server + GitHub fallback for new releases).
        services.AddHttpClient<IClientUpdateService, ClientUpdateService>();

        // Background update checker.
        services.AddSingleton<UpdateCheckBackgroundService>();

        // Background update downloader (opt-in auto-download).
        services.AddSingleton<UpdateDownloadBackgroundService>();

        // Sleep/resume monitor — re-syncs all contexts when the machine wakes.
        services.AddSingleton<SyncResumeService>();

        return services.BuildServiceProvider();
    }

    private async Task StartSyncManagerAsync(Microsoft.Extensions.Logging.ILogger logger, CancellationToken cancellationToken)
    {
        if (_syncManager is null || _services is null)
            return;

        try
        {
            // A killed run leaves a dead FUSE mount at the sync root, and the engine cannot
            // start over it (CreateDirectory fails with "already exists"). Detach it first.
            var persisted = await _syncManager.GetPersistedContextsAsync(cancellationToken);
            foreach (var registration in persisted)
            {
                StaleMountCleanup.TryDetach(registration.LocalFolderPath, logger);
            }

            // Per-context VFS providers are created and initialised by SyncContextManager while
            // each context starts (see SyncContextManager.StartContextInternalAsync).
            await _syncManager.LoadContextsAsync(cancellationToken);
            logger.LogInformation("Sync context manager loaded.");

            var trayVm = _services.GetRequiredService<TrayViewModel>();
            await trayVm.RefreshAccountsAsync();

            // Load persisted size-limit settings so running engines pick them up at startup.
            _ = _services.GetRequiredService<SettingsViewModel>();

            // First-run onboarding: prompt for account when none exist.
            var contexts2 = await _syncManager.GetContextsAsync();
            if (contexts2.Count == 0)
            {
                logger.LogInformation("No sync accounts configured. Launching first-run add-account flow.");
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var vm = _services.GetRequiredService<SettingsViewModel>();
                    await vm.BeginAddAccountFlowAsync();
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to start sync context manager.");
        }
    }

    private void OnSizeLimitDecisionRequested(object? sender, SizeLimitDecisionRequestedEventArgs e)
    {
        if (e.ContextId is null)
            return;

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var size = FormatBytes(e.SizeBytes);
                var limit = FormatBytes(e.LimitBytes);
                var dialog = new MessageBoxDialog(
                    "Folder exceeds size limit",
                    $"The folder '{e.RelativePath}' is {size} — over your {limit} limit. Sync it anyway, or skip it?",
                    MessageBoxButtons.YesNo);
                dialog.Show();

                var tcs = new TaskCompletionSource();
                dialog.Closed += (_, _) => tcs.TrySetResult();
                await tcs.Task;

                var syncFolder = dialog.DialogResult == MessageBoxResult.Yes;
                await _syncManager!.ApplySizeLimitDecisionAsync(e.ContextId.Value, e.RelativePath, syncFolder);
                await _syncManager.SyncNowAsync(e.ContextId.Value);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to apply folder size limit decision.");
            }
        });
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    // ── Shutdown ──────────────────────────────────────────────────────────

    private void RegisterPosixShutdownSignals(IClassicDesktopStyleApplicationLifetime desktop)
    {
        void HandleSignal(PosixSignalContext ctx)
        {
            ctx.Cancel = true; // Prevent immediate termination; we shut down gracefully.
            if (Interlocked.CompareExchange(ref _shutdownRequested, 1, 0) == 0)
            {
                // Fast-path shutdown: cancel background tasks, flush logs, exit.
                // Avoid Avalonia UI-thread work (tray icon, windows) — the
                // session is tearing down and the display may already be gone.
                _ = Task.Run(() =>
                {
                    try
                    { _cts?.Cancel(); }
                    catch { }
                    // Provider shutdowns run in parallel; each Linux FUSE unmount can wait up to
                    // 10 s, so allow slightly more than one mount's worth before exiting. Any
                    // straggler mount is detached on next start by StaleMountCleanup.
                    try
                    { _syncManager?.StopAllAsync(CancellationToken.None).Wait(TimeSpan.FromSeconds(12)); }
                    catch { }
                    Log.CloseAndFlush();
                    Environment.Exit(0);
                });
            }
        }

        _signalRegistrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGTERM, HandleSignal));
        _signalRegistrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGINT, HandleSignal));
        _signalRegistrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGHUP, HandleSignal));
    }

    private void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        // Avalonia's dispatcher shutdown enumerates TrayIcons on the UI thread; never mutate it
        // from the background cleanup task (crash: "Collection was modified" on Windows logoff).
        try { _trayIconManager?.Dispose(); }
        catch { /* best-effort */ }

        // Run the cleanup on a background thread (it must not touch the dispatcher during
        // shutdown — mutating TrayIcons there crashed with "Collection was modified" on
        // Windows logoff), but WAIT for it here. Main returns as soon as this handler finishes
        // and the CLR terminates thread-pool threads at process exit, so a fire-and-forget
        // Task.Run left the cleanup unfinished: the Windows Cloud Filter sync root stayed
        // registered after Quit (log ended at "Shutdown cleanup starting.").
        var cleanupTask = Task.Run(RunShutdownCleanup);
        if (!cleanupTask.Wait(TimeSpan.FromSeconds(20)))
        {
            _logger?.LogWarning(
                "Shutdown cleanup did not complete within 20s; exiting with VFS providers possibly still running.");
            Log.CloseAndFlush();
        }
    }

    private void RunShutdownCleanup()
    {
        // Guard against being called twice (OnExit + fallback timer).
        if (Interlocked.CompareExchange(ref _cleanupDone, 1, 0) != 0)
            return;

        _logger?.LogInformation("Shutdown cleanup starting.");

        try
        { _cts?.Cancel(); }
        catch { /* best-effort */ }

        try
        { _updateChecker?.Dispose(); }
        catch { /* best-effort */ }

        try
        { _updateDownloader?.Dispose(); }
        catch { /* best-effort */ }

        try
        { _resumeService?.Dispose(); }
        catch { /* best-effort */ }

        // Stop all sync engines gracefully (also shuts down each context's VFS provider).
        if (_syncManager is not null)
        {
            try
            { _syncManager.StopAllAsync().GetAwaiter().GetResult(); }
            catch { /* best-effort */ }

            _logger?.LogInformation("Shutdown cleanup: sync contexts stopped.");
        }

        if (_services is IAsyncDisposable asyncServices)
        {
            try
            { asyncServices.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch { /* best-effort */ }
        }
        else
        {
            try
            { (_services as IDisposable)?.Dispose(); }
            catch { /* best-effort */ }
        }

        foreach (var reg in _signalRegistrations)
        {
            try
            { reg.Dispose(); }
            catch { /* best-effort */ }
        }

        _logger?.LogInformation("Shutdown cleanup complete.");
        Log.CloseAndFlush();
    }
}
