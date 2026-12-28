# SyncTray: Initial Setup Sync-Mode Picker (Physical Sync vs Virtual Sync)

> Implementation plan for the desktop SyncTray client (`DotNetCloud.Client.SyncTray` +
> shared `DotNetCloud.Client.Core`).
> During the initial (first-run) setup flow the user must explicitly choose between
> **Physical sync** (all files downloaded to this device) and **Virtual sync / files on demand**
> (metadata placeholders, content downloaded on first access), instead of silently defaulting
> to Physical sync and burying the choice in Settings → General.

## Scope

- **Client-only.** No server, gRPC, or module changes.
- `DotNetCloud.Client.Core` (VFS capability flag, provider initialisation at context start,
  single-folder guard) and `DotNetCloud.Client.SyncTray` (setup dialog, settings persistence,
  Settings UI).
- Includes **multi-folder virtual sync** for a single account/server (e.g. `My Documents` +
  `My Music`): one VFS provider instance per synced folder (Step 5).
- Includes a related bug fix: the **Windows logoff tray-icon teardown crash**
  (`Collection was modified` in `TrayIcon.ShutdownStarted`, Step 7).
- Out of scope: per-folder storage mode (mode stays global per app), applying a mode switch
  made in Settings without a restart (still prompts for restart), macOS virtual sync
  (unsupported, `NoOpVirtualFileProvider`).

## Decisions (final — do not revisit)

| Topic                 | Decision                                                                                                                                       |
| --------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------- |
| When the picker shows | Only during **initial setup** — in `AddAccountDialog`, gated by a new persisted flag `HasChosenStorageMode` in `sync-tray-settings.json`. Hidden on later "Connect" flows and for existing installs that already chose (see Step 2). |
| Options               | **Physical sync** = `VirtualFileStorageMode.DownloadAll` (all files downloaded to this device). **Virtual sync** = `VirtualFileStorageMode.FilesOnDemand` (files on demand / placeholder sync). |
| Default selection     | **Physical sync** — matches today's behaviour and is the safe choice when the user is unsure.                                                    |
| Platform gating       | Virtual option is selectable only when the platform VFS provider supports it (Windows Cloud Filter, Linux FUSE). Otherwise it is shown disabled with a short note ("Virtual sync is not supported on this platform"). |
| Apply timing          | The chosen `VirtualFileSettings.StorageMode` is assigned and persisted **before** `ISyncContextManager.AddContextAsync` so the new engine is created with the right `VirtualFileMode` and its first sync pass is metadata-only (virtual) or download-all (physical). |
| No restart for setup  | VFS provider initialisation moves from `App.axaml.cs` into `SyncContextManager.StartContextInternalAsync` (before `engine.StartAsync`), so a context added at runtime mounts/registers immediately — the first-run picker needs no app restart. |
| Persisted flag        | `HasChosenStorageMode` is set to `true` after the account has been created successfully, regardless of which mode was chosen. It is **not** set when the user cancels the dialog. |
| Multi-folder virtual sync | Virtual mode applies to **every** synced folder of the account (e.g. `My Documents` + `My Music`). Each `SyncContext` gets its own `IVirtualFileProvider` instance (FUSE mount / Cloud Filter sync root) via an `IVirtualFileProviderFactory`. "Add Folder" stays enabled in virtual mode; overlapping/nested sync roots remain rejected. |
| Provider lifecycle    | `IVirtualFileProvider` changes from a DI singleton to per-context instances. `SyncContextManager` owns creation/initialisation (before engine start), shutdown on context removal and in `StopAllAsync`; `App.axaml.cs` no longer initialises or shuts down a single provider. |
| Provider init failure | A per-context provider is created and initialised inside `StartContextInternalAsync`; if `InitializeAsync` throws, the provider is disposed and the existing per-context catch registers the context offline with the error message (user can switch to Physical sync in Settings). No silent fallback that would leave a virtual context without its provider. |

## Background (current behaviour)

- **First-run onboarding:** `App.axaml.cs` → `StartSyncManagerAsync` checks
  `GetContextsAsync().Count == 0` and calls `SettingsViewModel.BeginAddAccountFlowAsync()`.
- **`AddAccountDialog`** (`Views/AddAccountDialog.axaml(.cs)`) collects only **Server URL** and
  **Sync folder** (default `~/synctray`), then returns
  `AddAccountResult(ServerUrl, LocalFolderPath)`. The view-model is declared in the `.axaml.cs`
  and uses reflection bindings (no `AvaloniaUseCompiledBindingsByDefault`).
- **`SettingsViewModel.AddAccountAsync`** runs the OAuth2 PKCE flow, then calls
  `_syncManager.AddContextAsync(data)`. `SyncContextManager.StartContextInternalAsync` →
  `CreateEngine` sets `VirtualFileMode = _virtualFileSettings?.StorageMode == VirtualFileStorageMode.FilesOnDemand`
  and `InitialSyncOnStartup = true`, so sync starts immediately.
- **`VirtualFileSettings.StorageMode`** is a process-wide singleton
  (`services.AddSingleton<VirtualFileSettings>()` in `ClientCoreServiceExtensions.cs`),
  default `DownloadAll`, persisted as `StorageMode` in `sync-tray-settings.json`
  (`SettingsViewModel.LoadLocalSettings` / `PersistLocalSettingsAsync`,
  `SyncTrayLocalSettings`).
- **Where users can change it today:** only **Settings → General → Storage Mode**
  (`SettingsWindow.axaml`, two `RadioButton`s, ~lines 280-305). The `StorageMode` setter shows a
  confirmation ("Restart DotNetCloud Sync to apply the change") and persists. There is **no
  prompt during first-run setup**.
- **VFS provider initialisation** currently happens only in `App.axaml.cs`
  (`StartSyncManagerAsync`): when `StorageMode == FilesOnDemand`, it loops over persisted
  contexts and calls `_vfsEngine.VirtualFileProvider.InitializeAsync(syncContext)` — i.e. only
  for contexts that existed at startup. Contexts added later (first-run or `AddFolderAsync`)
  never get their provider initialised until the next restart.
  `VirtualFileSyncEngine.StartAsync` contains similar logic but `SyncContextManager` does not
  use `VirtualFileSyncEngine` — it creates `SyncEngine` directly.
- **Providers:** Windows `CloudFilterSyncProvider`, Linux `FuseSyncFilesystem`,
  macOS `NoOpVirtualFileProvider` (stub), selected in `ClientCoreServiceExtensions.cs`
  (~lines 75-86) and registered as a **DI singleton**. All implementations hold a single
  `_syncRootPath` / `_dbPath` (plus one callback handler / one mount thread), so virtual mode
  is effectively **single-context** today: the startup loop re-initialises the singleton per
  context, last one wins.
- **Multi-folder sync:** `SyncContextManager.AddFolderAsync` creates one
  `SyncContextRegistration` per local folder (own `contextId`, data directory, `state.db`,
  same account tokens), and every folder runs its own `SyncEngine`. Virtual mode therefore
  needs one provider instance per context (see Step 5).
- **`TrayViewModel`** starts its 30-second VFS status timer in the constructor only when
  `StorageMode == FilesOnDemand`. A mode chosen during first-run setup happens *after* the
  tray view-model is constructed, so the timer would otherwise not start until next launch.

## Repository conventions (MUST follow)

- File-scoped namespaces, nullable enabled, `TreatWarningsAsErrors` (via `Directory.Build.props`).
- XML doc comments on public members.
- `src/Clients/DotNetCloud.Client.SyncTray/Properties/AssemblyInfo.cs` has
  `InternalsVisibleTo("DotNetCloud.Client.SyncTray.Tests")` — `internal` test seams are allowed.
- Avalonia bindings in SyncTray are **reflection-based**; `{Binding !IsBusy}` and
  `EnumConverters.IsEqual` / `IsNotEqual` are the existing patterns (see `SettingsWindow.axaml`).
- Test method naming: `MethodName_Condition_ExpectedResult` (Arrange-Act-Assert).
- After implementation, update `docs/IMPLEMENTATION_CHECKLIST.md` and
  `docs/MASTER_PROJECT_PLAN.md` with targeted edits, and `docs/user/SYNC_CLIENT.md` /
  `docs/clients/desktop/SETUP.md` (user-facing first-run description).

---

## Step 1 — `IVirtualFileProvider`: add platform capability flag

**Files:**

- `src/Clients/DotNetCloud.Client.Core/VirtualFiles/IVirtualFileProvider.cs`
- `src/Clients/DotNetCloud.Client.Core/Platform/Windows/CloudFilterSyncProvider.cs`
- `src/Clients/DotNetCloud.Client.Core/Platform/Linux/FuseSyncFilesystem.cs`
- `src/Clients/DotNetCloud.Client.Core/VirtualFiles/NoOpVirtualFileProvider.cs`
- Test fakes under `tests/` implementing `IVirtualFileProvider`.

Add to `IVirtualFileProvider`:

```csharp
/// <summary>
/// Gets whether this platform provider supports virtual (files-on-demand) sync.
/// </summary>
bool SupportsVirtualFiles { get; }
```

- `CloudFilterSyncProvider` → `true`
- `FuseSyncFilesystem` → `true`
- `NoOpVirtualFileProvider` → `false`

This keeps the UI platform-agnostic (the dialog asks the provider, not `OperatingSystem`).

## Step 2 — `SyncTrayLocalSettings`: persist "user has chosen a storage mode"

**File:** `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/SettingsViewModel.cs`

Add to `SyncTrayLocalSettings`:

```csharp
/// <summary>Whether the user has completed the storage-mode choice (initial setup picker).</summary>
public bool HasChosenStorageMode { get; init; }
```

In `SettingsViewModel`:

- Add `private bool _hasChosenStorageMode;` and `internal bool HasChosenStorageMode => _hasChosenStorageMode;`
  (test seam).
- `LoadLocalSettings`: `_hasChosenStorageMode = settings.HasChosenStorageMode;`
- `PersistLocalSettingsAsync`: write `HasChosenStorageMode = _hasChosenStorageMode`.
- Expose a private helper `ApplyInitialStorageModeChoice(VirtualFileStorageMode mode)` that
  sets `_hasChosenStorageMode = true`, assigns `_vfsSettings.StorageMode = mode`
  (bypassing the confirmation dialog used by the `StorageMode` setter), raises
  `OnPropertyChanged(nameof(StorageMode))`, and persists local settings.

> Existing installs have contexts already, so `StartSyncManagerAsync` never re-enters
> onboarding; a missing `HasChosenStorageMode` (deserialises to `false`) is therefore only
> seen by genuinely new setups or after the account was removed.

## Step 3 — `AddAccountDialog`: add the "Sync mode" section

**Files:**

- `src/Clients/DotNetCloud.Client.SyncTray/Views/AddAccountDialog.axaml`
- `src/Clients/DotNetCloud.Client.SyncTray/Views/AddAccountDialog.axaml.cs`

### View-model changes

- Constructor signature becomes
  `AddAccountDialogViewModel(string defaultServerUrl, Window owner, bool showStorageModePicker = false, bool supportsVirtualFiles = true)`
  (defaults preserve existing call sites).
- New properties:
  - `bool ShowStorageModePicker` (init)
  - `bool SupportsVirtualFiles` (init)
  - `VirtualFileStorageMode SelectedStorageMode` (default `VirtualFileStorageMode.DownloadAll`)
  - `bool IsVirtualModeSelected => SelectedStorageMode == VirtualFileStorageMode.FilesOnDemand`
    (raises `OnPropertyChanged` when `SelectedStorageMode` changes, for the hint text)
- `AddAccountResult` becomes
  `record AddAccountResult(string ServerUrl, string LocalFolderPath, VirtualFileStorageMode? StorageMode)`.
  `StorageMode` is `null` when the picker is hidden; `Confirm()` validates that a virtual choice
  is only returned when `SupportsVirtualFiles` is `true` (otherwise forces `DownloadAll`).

### XAML changes

Insert a "Sync mode" block below the existing Server URL / Sync folder grid, bound to the
existing styles:

```xml
<StackPanel Spacing="4" IsVisible="{Binding ShowStorageModePicker}">
    <TextBlock Text="Sync mode" FontWeight="SemiBold" />
    <RadioButton GroupName="SyncMode"
                 Content="Physical sync — download all files to this device"
                 IsChecked="{Binding SelectedStorageMode, Converter={x:Static vm:EnumConverters.IsEqual}, ConverterParameter={x:Static vf:VirtualFileStorageMode.DownloadAll}}" />
    <RadioButton GroupName="SyncMode"
                 Content="Virtual sync — files on demand (download when opened)"
                 IsEnabled="{Binding SupportsVirtualFiles}"
                 IsChecked="{Binding SelectedStorageMode, Converter={x:Static vm:EnumConverters.IsEqual}, ConverterParameter={x:Static vf:VirtualFileStorageMode.FilesOnDemand}}" />
    <TextBlock Text="Virtual sync is not supported on this platform."
               FontSize="11" Foreground="#8A9AB5"
               IsVisible="{Binding !SupportsVirtualFiles}" />
</StackPanel>
```

Add `xmlns:vf="clr-namespace:DotNetCloud.Client.Core.VirtualFiles;assembly=DotNetCloud.Client.Core"`
to the window (same as `SettingsWindow.axaml`). The window already uses
`SizeToContent="Height"`, so no fixed-height change is needed.

## Step 4 — `SettingsViewModel`: wire the picker into the add-account flow

**File:** `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/SettingsViewModel.cs`

- Append an optional constructor parameter
  `IVirtualFileProviderFactory? virtualFileProviderFactory = null` **after**
  `string? localSettingsPath = null` so existing positional test constructors keep compiling
  (DI supplies the factory from Step 5). Store as `_virtualFileProviderFactory`.
- `BeginAddAccountFlowAsync`:

  ```csharp
  var showPicker = !_hasChosenStorageMode;
  var supportsVirtual = _virtualFileProviderFactory?.SupportsVirtualFiles ?? false;
  var dialog = new AddAccountDialog(AddAccountServerUrl, showPicker, supportsVirtual);
  ```

  On result, pass the chosen mode through:
  `await AddAccountAsync(result.ServerUrl, result.LocalFolderPath, result.StorageMode);`
- `AddAccountAsync(string serverUrl, string localFolderPath, VirtualFileStorageMode? storageMode = null, CancellationToken cancellationToken = default)`:
  - Keep all existing validation first (empty URL, invalid URI, empty folder).
  - If `storageMode` is non-null, assign `_vfsSettings.StorageMode = storageMode.Value`
    **before** `_syncManager.AddContextAsync(...)` so `CreateEngine` picks up
    `VirtualFileMode` for the new context; persist `_vfsSettings` via
    `PersistVirtualFileSettingsAsync()`.
  - After `AddContextAsync` completes successfully, if `storageMode` is non-null set
    `_hasChosenStorageMode = true` and persist local settings, then call
    `_trayVm.RefreshVfsMode()` (Step 6). If the add fails, leave `_hasChosenStorageMode`
    unchanged so the user is prompted again next time.
  - Do **not** use the `StorageMode` property setter (it shows the "restart to apply"
    confirmation, which is wrong for a not-yet-started context).
- Leave `CanAddFolder` unchanged (`HasAccount && !IsAddingFolder`) — "Add Folder" stays
  enabled in virtual mode because multi-folder virtual sync is supported (Step 5).

## Step 5 — Per-context VFS providers (multi-folder virtual sync)

**Files:**

- `src/Clients/DotNetCloud.Client.Core/VirtualFiles/IVirtualFileProviderFactory.cs` (new)
- `src/Clients/DotNetCloud.Client.Core/ClientCoreServiceExtensions.cs`
- `src/Clients/DotNetCloud.Client.Core/Sync/SyncContextManager.cs`
- `src/Clients/DotNetCloud.Client.Core/Platform/Linux/FuseSyncFilesystem.cs`
- `src/Clients/DotNetCloud.Client.SyncTray/App.axaml.cs`

Virtual mode must serve **every** synced folder of the account (e.g. `My Documents` + `My Music`),
each a separate `SyncContext` with its own local root, `state.db` and transfer client. The
providers are already single-root-per-instance; the fix is one provider instance per context
instead of a shared singleton.

1. **Factory:** add `IVirtualFileProviderFactory` under `VirtualFiles/`:

   ```csharp
   /// <summary>Creates platform-appropriate virtual file providers (one per sync context).</summary>
   public interface IVirtualFileProviderFactory
   {
       /// <summary>Gets whether the platform supports virtual (files-on-demand) sync.</summary>
       bool SupportsVirtualFiles { get; }

       /// <summary>Creates a new, uninitialised provider instance for a single sync context.</summary>
       IVirtualFileProvider Create();
   }
   ```

   In `ClientCoreServiceExtensions.cs`, replace the singleton registration
   (`services.AddSingleton<IVirtualFileProvider, …>()`, ~lines 77-83) with a factory
   registration that resolves the same constructor dependencies and instantiates
   `CloudFilterSyncProvider` (Windows), `FuseSyncFilesystem` (Linux) or
   `NoOpVirtualFileProvider` (else). The factory's `SupportsVirtualFiles` mirrors the provider
   flag from Step 1. `SettingsViewModel` (Step 4) takes `IVirtualFileProviderFactory?` instead
   of a provider so it can read `SupportsVirtualFiles`.

2. **`SyncContextManager`:** replace the shared-provider assumption with per-context providers:
   - Constructor gains an optional `IVirtualFileProviderFactory? vfsProviderFactory = null`
     (DI supplies it; optional keeps existing tests compiling).
   - Add an `IVirtualFileProvider? VfsProvider` member to `RunningContext` (or a
     `Dictionary<Guid, IVirtualFileProvider>` guarded by `_lock`).
   - In `StartContextInternalAsync`, **before** `await engine.StartAsync(syncContext, cancellationToken)`:

     ```csharp
     IVirtualFileProvider? vfsProvider = null;
     if (engine.VirtualFileMode && _vfsProviderFactory is not null)
     {
         vfsProvider = _vfsProviderFactory.Create();
         await vfsProvider.InitializeAsync(syncContext, cancellationToken);
     }
     ```

     Store `vfsProvider` on the `RunningContext`. If `InitializeAsync` throws, dispose the
     provider and rethrow — the existing catch in `AddContextAsync` / `AddFolderAsync` /
     `LoadContextsAsync` logs it and registers the context offline with the message (no new
     error path). The provider gets this context's `TransferClient`, so each folder's hydration
     uses the right authenticated client.
   - `StopAllAsync`: alongside stopping/disposing each engine, call `ShutdownAsync` +
     `DisposeAsync` on that context's provider (in parallel across contexts).
   - `RemoveContextAsync`: shut down + dispose the removed context's provider (Linux
     `fusermount3 -u` can wait up to 10 s — capture the provider under `_lock` and shut it down
     **after** releasing the lock, alongside the existing best-effort server unregistration).
     This also fixes the current gap where a removed folder stays mounted until app exit.

3. **`App.axaml.cs`:** delete `_vfsEngine` / `_vfsSettings` startup provider-initialisation
   (the `foreach (var reg in registrations) { … _vfsEngine.VirtualFileProvider.InitializeAsync(…) }`
   block) and the `_vfsEngine.VirtualFileProvider.ShutdownAsync()` call in `RunShutdownCleanup` —
   provider lifecycle is now owned by `SyncContextManager` (init at context start, shutdown on
   removal and `StopAllAsync`, which both `RunShutdownCleanup` and the POSIX signal handler
   already call). Keep the `StaleMountCleanup.TryDetach(registration.LocalFolderPath, …)` loop:
   it is stateless and per-path, so it already cleans up leftover mounts for every folder.
   `VirtualFileSyncEngine` loses its last consumer (`App.axaml.cs`); its DI registration may be
   removed in this step or left for a follow-up cleanup.

4. **Remove the single-folder restriction:** `AddFolderAsync` no longer rejects virtual mode —
   the new folder goes through `StartContextInternalAsync` and gets its own provider/mount.
   Overlapping/nested local roots must keep being rejected by the existing overlap validation
   (a FUSE mount inside another mount is unsupported) — add a regression test for this.

5. **Linux (`FuseSyncFilesystem`) — multi-mount adjustments:**
   - `MountFuse` currently passes `-o fsname=dotnetcloud-{SanitizeFsName(displayName)}` where
     `displayName` is the **account** name — two folders of one account would be
     indistinguishable in `/proc/mounts`. Include a per-folder discriminator (sanitized leaf
     folder name or short context id): `fsname=dotnetcloud-{name}-{folder}`.
   - Each instance already owns its own `_mountThread`, `_operations`, `_shutdownCts`,
     `_syncRootPath`, `_dbPath`; nothing static except `FuseNativeLibrary.EnsureResolver()`
     (idempotent) and `StaleMountCleanup` (stateless).
   - `CheckFuseAvailability` (`which fusermount3` + `/dev/fuse` check) runs per mount init —
     acceptable as-is (or cache once); multiple FUSE mounts per user are normal (one
     `/dev/fuse` fd each).
   - `LruCacheManager` and `VirtualFileSettings.PinList` are keyed by absolute local path, so
     sharing them across roots is safe; the cache budget (`MaxCacheSizeBytes`) stays global per app.
   - **Must be live-verified:** concurrent `Fuse.Mount` sessions from multiple instances and
     `libfuse` signal handling on logout/SIGTERM; `auto_unmount` + startup `StaleMountCleanup`
     are the safety nets.
   - The POSIX signal handler in `App.axaml.cs` waits only **3 seconds** for
     `StopAllAsync`, while each `UnmountFuse` waits up to 10 s for `fusermount3 -u`. Ensure
     provider shutdowns run in parallel inside `StopAllAsync` (and consider raising the
     signal-handler wait or shortening the per-mount wait) so logout unmounts all folders; any
     stragglers are detached on next start by `StaleMountCleanup`.

6. **Windows (`CloudFilterSyncProvider`) — multi-root adjustments:**
   - No structural change: `_connectionKey`, `_syncRootPath`, `_dbPath` and `_callbacks` are
     already instance fields; `CfRegisterSyncRoot` / `CfConnectSyncRoot` take one root and return
     a per-connection key, and `ShutdownAsync` already calls `CfDisconnectSyncRoot` +
     `CfUnregisterSyncRoot` for its own root (now invoked per context).
   - `ProviderName`/`ProviderId` are shared constants — normal for one cloud provider with
     multiple sync roots.

## Step 6 — `TrayViewModel`: pick up a mode chosen after construction

**File:** `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/TrayViewModel.cs`

- Extract the constructor's timer block into `internal void RefreshVfsMode()` that starts the
  30-second VFS status timer when `StorageMode == FilesOnDemand` (and no timer exists) and
  disposes it otherwise. Call it from the constructor and expose it so
  `SettingsViewModel.AddAccountAsync` can call it right after the first-run choice.
- `RefreshVfsStatsAsync` already loops **all** contexts (reading each folder's `state.db`), so
  the aggregated cloud-only/hydrated counts need no change for multi-folder virtual sync.

## Step 7 — Fix Windows logoff tray-icon teardown crash

**Files:**

- `src/Clients/DotNetCloud.Client.SyncTray/App.axaml.cs`
- `src/Clients/DotNetCloud.Client.SyncTray/TrayIconManager.cs`

**Observed crash** (Windows Application event log, `.NET Runtime` event 1026 at logoff,
12/28/2026 10:58):

```
Application: dotnetcloud-sync-tray.exe
System.InvalidOperationException: Collection was modified; enumeration operation may not execute.
   at Avalonia.Collections.AvaloniaList`1.Enumerator.MoveNext()
   at Avalonia.Controls.TrayIcon.DisposeIcons(IEnumerable`1 icons)
   at Avalonia.Controls.TrayIcon.ShutdownStarted(Object sender, EventArgs e)
   at Avalonia.Threading.Dispatcher.StartShutdownImpl()
   at Avalonia.Threading.Dispatcher.InvokeShutdown()
   at Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime.DoShutdown(...)
   at Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime.OnShutdownRequested(...)
   at Avalonia.Win32.Win32Platform.WndProc(...)
```

**Root cause:** on Windows logoff (WM_ENDSESSION) Avalonia's `DoShutdown` →
`Dispatcher.InvokeShutdown` → `TrayIcon.ShutdownStarted` → `DisposeIcons(Icons)` enumerates the
app's `TrayIcons` `AvaloniaList` on the UI thread. At the same time `App.OnExit` runs
`RunShutdownCleanup()` on a thread-pool thread (`Task.Run`), which calls
`_trayIconManager.Dispose()` → `DetachFromApplication()` → `_trayIcons.Remove(_trayIcon)` —
mutating that same list off the UI thread while it is being enumerated → unhandled
`InvalidOperationException` on the UI thread → process terminated (the "crashed" message). The
tray **Quit** path detaches the icon on the UI thread in `OnQuitClicked` first, which is why
only logoff crashes.

**Changes:**

1. `App.axaml.cs` — `OnExit`: dispose the tray icon **synchronously on the UI thread** before
   starting the background cleanup:

   ```csharp
   private void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
   {
       // Avalonia's dispatcher shutdown enumerates TrayIcons on the UI thread; never mutate it
       // from the background cleanup task (crash: "Collection was modified" on Windows logoff).
       try { _trayIconManager?.Dispose(); }
       catch { /* best-effort */ }

       _ = Task.Run(() =>
       {
           RunShutdownCleanup();
           Environment.Exit(0);
       });
   }
   ```

   Remove the `_trayIconManager?.Dispose()` call from `RunShutdownCleanup`. `OnExit` is raised
   after Avalonia's dispatcher shutdown has begun (`TrayIcon.ShutdownStarted` may already have
   disposed the icons), so `TrayIconManager.Dispose()` must tolerate an already-disposed icon
   (step 2).

2. `TrayIconManager`:
   - `Dispose()`: make idempotent (capture and null out `_trayIcon` / `_trayIcons` first, wrap
     in try/catch); unsubscribe both `_trayVm.PropertyChanged` and
     `_trayVm.OpenQuickReplyRequested`; only touch `_trayIcons` / `_trayIcon` when
     `Dispatcher.UIThread.CheckAccess()` is true. Off the UI thread, skip the collection
     mutation (never call `Remove` on `_trayIcons`) — Avalonia's `ShutdownStarted` owns
     disposal in that case.
   - `DetachFromApplication()`: guard with `Dispatcher.UIThread.CheckAccess()` so it can never
     mutate `TrayIcons` from a background thread (protects `OnQuitClicked` and `Dispose`
     callers).
   - `OnTrayViewModelChanged`: in the posted UI callback, `if (_trayIcon is null) return;` before
     dereferencing `_trayIcon` — a queued update can arrive after `Dispose()` set it to null,
     otherwise producing a `NullReferenceException` on the dispatcher thread during teardown.

3. Optional hardening: subscribe `AppDomain.CurrentDomain.UnhandledException` in
   `Program.Main` / `App` to best-effort `Log.Logger.Error(...)` + `Log.CloseAndFlush()` before
   termination, so future shutdown crashes leave a log entry.

4. Live verification: Windows logoff (Start → Sign out, or `shutdown /l`) → SyncTray exits
   cleanly, no `.NET Runtime` event 1026 and no crash dialog; normal tray **Quit** still removes
   the icon immediately; SyncTray restarts cleanly on next login.

## Step 8 — Tests

**`tests/DotNetCloud.Client.SyncTray.Tests/`**

- New `AddAccountDialogViewModelTests.cs`:
  - `SelectedStorageMode_DefaultsToDownloadAll`
  - `Confirm_WithPickerHidden_ReturnsNullStorageMode`
  - `Confirm_WithPhysicalSyncSelected_ReturnsDownloadAll`
  - `Confirm_WithVirtualSyncSelected_ReturnsFilesOnDemand`
  - `Confirm_WhenVirtualUnsupported_DoesNotReturnFilesOnDemand`
- `SettingsViewModelTests.cs`:
  - `AddAccountAsync_WithVirtualMode_SetsStorageModeBeforeAddContext` (record call order on the
    fake manager)
  - `AddAccountAsync_WithVirtualMode_PersistsHasChosenStorageMode`
  - `AddAccountAsync_WhenAddContextFails_DoesNotSetHasChosenStorageMode`
  - `CanAddFolder_WhenFilesOnDemand_RemainsTrue`
  - Existing `AddAccountAsync_*` tests continue to pass unchanged (optional parameters).
- `TrayIconManagerTests.cs` (logoff fix, where testable without a live UI):
  - `Dispose_WhenCalledTwice_DoesNotThrow`
  - `Dispose_WithoutApplicationAttached_DoesNotThrow`
  - `TrayIconTeardown_OffUiThread_DoesNotMutateTrayIcons` (via a `Dispatcher.UIThread.CheckAccess`
    seam / internal helper; the real WM_ENDSESSION path is covered by live verification).

**`tests/DotNetCloud.Client.Core.Tests/`**

- Fake `IVirtualFileProvider` and `IVirtualFileProviderFactory` recording `Create`,
  `InitializeAsync`, `ShutdownAsync`, `DisposeAsync` calls.
- `StartContext_VirtualMode_CreatesAndInitializesProviderBeforeEngineStart`
- `StartContext_TwoVirtualFolders_CreatesDistinctProvidersWithOwnContexts` — two contexts
  (e.g. Documents + Music) each get a separate provider initialised with their own
  `SyncContext` (`LocalFolderPath`, `StateDatabasePath`, `TransferClient`).
- `StartContext_DownloadAll_DoesNotCreateProvider`
- `StartContext_WhenProviderInitThrows_DisposesProviderAndRegistersOfflineContext`
- `RemoveContext_WhenVirtual_ShutsDownOnlyThatProvider`
- `StopAll_WhenVirtual_ShutsDownAllProviders`
- `AddFolder_WhenVirtualMode_StartsWithOwnProvider` (single-folder guard removed)
- `AddFolder_WhenLocalRootOverlapsExisting_StillRejected` (nested-mount regression guard)

**Manual verification (required before commit):**

- Delete `sync-tray-settings.json` and the sync data root; launch SyncTray → picker is shown.
  - Choose **Virtual sync** (Linux: verify the FUSE mount appears at the chosen folder and
    files show as placeholders without full download; Windows: verify Cloud Filter placeholders).
  - Choose **Physical sync** → files download normally.
- Existing install with contexts: no picker on launch; Settings → Storage Mode unchanged.
- Cancel the setup dialog → no settings written (`HasChosenStorageMode` stays `false`).
- **Multi-folder virtual sync:** with virtual mode active, use **Add Folder** to add a second
  folder (e.g. `My Music` alongside `My Documents`):
  - Linux: both paths appear in `/proc/mounts` as separate `dotnetcloud-*` FUSE mounts with
    distinct `fsname`s; opening a file in each hydrates only that file; both folders' files
    show as placeholders without full download.
  - Windows: both folders show Cloud Filter placeholders / status icons.
  - Restart with two virtual folders: both mounts/roots restore cleanly (no stale-mount error).
  - Remove one virtual folder → only its mount/root is unmounted/unregistered; the sibling
    stays mounted and syncing.
  - Linux SIGTERM / logout → all mounts unmounted with no leftover `/proc/self/mountinfo` entries.
- **Windows logoff (Step 7):** sign out of Windows → SyncTray exits without a crash dialog;
  Windows Application log has no `.NET Runtime` event 1026 for `dotnetcloud-sync-tray.exe`;
  tray **Quit** still removes the icon immediately.

## Step 9 — Documentation updates

- `docs/user/SYNC_CLIENT.md` — "Connecting Your Account": mention the first-run **Sync mode**
  choice (Physical sync vs Virtual sync), what each means, and that it can be changed later in
  Settings → General → Storage Mode.
- `docs/clients/desktop/SETUP.md` — document the first-run choice and multi-folder virtual
  sync (one mount/placeholder root per synced folder).
- `docs/README.md` — add this plan to the "Desktop sync (SyncTray) and sync hardening" table.
- After implementation: update `docs/IMPLEMENTATION_CHECKLIST.md` and
  `docs/MASTER_PROJECT_PLAN.md` (targeted edits, `✓`/`☐` checkbox format).

## File manifest

| File | Change |
| ---- | ------ |
| `src/Clients/DotNetCloud.Client.Core/VirtualFiles/IVirtualFileProvider.cs` | Add `SupportsVirtualFiles` |
| `src/Clients/DotNetCloud.Client.Core/VirtualFiles/IVirtualFileProviderFactory.cs` (new) | Per-context provider factory |
| `src/Clients/DotNetCloud.Client.Core/ClientCoreServiceExtensions.cs` | Singleton provider → `IVirtualFileProviderFactory` registration |
| `src/Clients/DotNetCloud.Client.Core/Platform/Windows/CloudFilterSyncProvider.cs` | `SupportsVirtualFiles => true` (no structural change) |
| `src/Clients/DotNetCloud.Client.Core/Platform/Linux/FuseSyncFilesystem.cs` | `SupportsVirtualFiles => true`, per-folder unique `fsname` |
| `src/Clients/DotNetCloud.Client.Core/VirtualFiles/NoOpVirtualFileProvider.cs` | `SupportsVirtualFiles => false` |
| `src/Clients/DotNetCloud.Client.Core/Sync/SyncContextManager.cs` | Provider factory, per-context providers, init before engine start, shutdown on remove/stop, remove single-folder guard |
| `src/Clients/DotNetCloud.Client.SyncTray/App.axaml.cs` | Remove single-provider init/shutdown (`_vfsEngine`); dispose tray icon on UI thread in `OnExit` (Step 7) |
| `src/Clients/DotNetCloud.Client.SyncTray/TrayIconManager.cs` | UI-thread-safe, idempotent `Dispose`/`DetachFromApplication`; null-guard posted callbacks (Step 7) |
| `src/Clients/DotNetCloud.Client.SyncTray/Views/AddAccountDialog.axaml(.cs)` | Sync-mode picker UI, `AddAccountResult.StorageMode` |
| `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/SettingsViewModel.cs` | `HasChosenStorageMode`, apply mode before `AddContextAsync` |
| `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/TrayViewModel.cs` | `RefreshVfsMode()` timer lifecycle |
| `tests/DotNetCloud.Client.SyncTray.Tests/…` | New `AddAccountDialogViewModelTests`, extend `SettingsViewModelTests` and `TrayIconManagerTests` |
| `tests/DotNetCloud.Client.Core.Tests/…` | Per-context provider create/init/shutdown tests, overlap regression |
| `docs/user/SYNC_CLIENT.md`, `docs/clients/desktop/SETUP.md`, `docs/README.md` | Docs |

## Known limitations (carried, not fixed here)

- Storage mode is global per app — an account cannot mix virtual and physical folders.
- Nested/overlapping sync folders remain rejected (a FUSE mount inside another mount is
  unsupported).
- Switching storage mode from Settings still requires a restart (existing behaviour).
