# Desktop Client — Setup & Installation

> **Last Updated:** 2026-08-18

---

## Prerequisites

- **DotNetCloud server** — a running DotNetCloud instance to connect to
- **Windows 10+** or **Linux** (Debian/Ubuntu recommended)

> End users should install from release installers. No .NET SDK is required on client machines.

> Required model: one desktop-client installation and account setup per OS user account.
> On shared machines, each OS user must install/run the client from their own login session.
> Shared-machine hard isolation across multiple concurrently active OS users is planned but not yet fully enforced across all local sync state boundaries.

---

## Installation

### Windows

1. **Recommended (ZIP bundle):** Download from [GitHub Releases](https://github.com/LLabmik/DotNetCloud/releases):

   - `dotnetcloud-desktop-client-win-x64-<version>.zip`

2. **Optional (MSIX):** `dotnetcloud-sync-tray-win-x64-<version>.msix` is built only when the
   packaging script is run with `-BuildMsix` (it needs a signing certificate); CI releases do not
   publish it.

3. **Extract** the zip to a folder.

4. **Install** from an elevated Command Prompt (`cmd.exe`):

   ```cmd
   install.cmd
   ```

   PowerShell fallback (if script execution is allowed):

   ```powershell
   .\Install-DesktopClient.ps1
   ```

   The installer also creates a **Start Menu** shortcut (`DotNetCloud SyncTray`, branded with the DotNetCloud logo) so the app appears in Start-menu search, and registers auto-start on login.

5. **Verify package is installed:**

   ```powershell
   Get-AppxPackage -Name "DotNetCloud.SyncTray"
   ```

6. **Run SyncTray:**

   ```powershell
   Start-Process "shell:AppsFolder\DotNetCloud.SyncTray_xrs2wr7p8d2rc!SyncTray"
   ```

7. **Auto-start SyncTray on login:** Installer registers a per-user startup entry.


### Linux

1. **Download installer bundle** from GitHub Releases:

   - `dotnetcloud-desktop-client-linux-x64-<version>.tar.gz`

2. **Extract** the archive:

   ```bash
   tar -xzf dotnetcloud-desktop-client-linux-x64-<version>.tar.gz
   cd linux-x64
   ```

3. **Install SyncTray:**

   ```bash
   # Per-user install (recommended — installs under ~/.local/share, no root required,
   # and future auto-updates apply in-place without a password prompt)
   ./install.sh

   # System-wide install for all users (installs under /opt)
   sudo ./install.sh
   ```

4. **Launch SyncTray in your desktop session:**

   ```bash
   dotnetcloud-sync-tray
   ```

5. **Auto-start SyncTray on login:** Open SyncTray, go to `Settings -> General`, and enable `Start DotNetCloud Sync at graphical login`. This writes `~/.config/autostart/dotnetcloud-sync-tray.desktop` (or `$XDG_CONFIG_HOME/autostart/...`).

6. **Install models:**

   - **Per-user** (`./install.sh`, run as your normal user): installs to `~/.local/share/dotnetcloud-desktop-client/SyncTray/`, with a per-user launcher at `~/.local/bin/dotnetcloud-sync-tray` and per-user `.desktop` entry/icon. No root needed. Auto-updates replace the files in place (no password prompt).
   - **System-wide** (`sudo ./install.sh`): installs to `/opt/dotnetcloud-desktop-client/SyncTray/` with a `/usr/local/bin` launcher and system `.desktop` entry/icon. Auto-updates escalate the copy via `pkexec` (one password prompt per update).
   - Both models store app data/logs under `~/.local/share/DotNetCloud` (or `$XDG_DATA_HOME/DotNetCloud`).

> **Note:** There is no separate background service. SyncTray is a single process that owns the full sync lifecycle (sync engine, file watcher, chunked uploads/downloads). Single-instance enforcement is via file lock.

## Updating to a New Client Version

### Windows

1. Download the new `dotnetcloud-desktop-client-win-x64-<version>.zip`.
2. Extract and run `Install-DesktopClient.ps1` again as Administrator.
3. The installer updates the existing package in place and preserves sync state/config under existing data paths.

### Linux

1. Download the new `dotnetcloud-desktop-client-linux-x64-<version>.tar.gz`.
2. Extract and re-run the installer using the same mode as your original install:
   - Per-user: `./install.sh`
   - System-wide: `sudo ./install.sh`
3. The installer replaces binaries in place and preserves sync state/config.

> Normally you don't need to do this by hand: SyncTray's built-in updater (tray → settings → check for updates) downloads and applies new versions automatically.

## Multi-User Machine Guidance (Current)

- Install and run the desktop client under the specific OS account that owns the sync data.
- Example: if `alice` and `bob` both use the same PC, `alice` installs/configures while logged in as `alice`, and `bob` repeats installer + setup while logged in as `bob`.
- Do not treat a single system-level install as safely isolated for multiple concurrently active desktop users yet.
- If multiple people share a machine today, use separate OS accounts and validate one account at a time during testing.

## Build From Source (Maintainers/Developers)

If you are building installers yourself (CI or local packaging host), use:

```powershell
.\tools\packaging\build-desktop-client-bundles.ps1 -Version "<version>" -Configuration "Release"

# Optional: Build zip/tar bundles and MSIX together (Windows host)
.\tools\packaging\build-desktop-client-bundles.ps1 -Version "<version>" -Configuration "Release" -BuildMsix

# Optional: Build SyncTray MSIX (Windows only)
.\tools\packaging\build-desktop-client-msix.ps1 -Version "<version>" -Configuration "Release"
```

Linux/macOS developers can run the bash wrapper:

```bash
./tools/packaging/build-desktop-client-bundles.sh <version> Release ./artifacts/installers
```

Example:

```bash
./tools/packaging/build-desktop-client-bundles.sh 0.1.0-alpha Release ./artifacts/installers
```

Output artifacts:

- `artifacts/installers/dotnetcloud-desktop-client-linux-x64-<version>.tar.gz`
- `artifacts/installers/dotnetcloud-desktop-client-win-x64-<version>.zip`
- `artifacts/installers/dotnetcloud-sync-tray-win-x64-<version>.msix`
- `artifacts/installers/dotnetcloud-desktop-client-linux-x64-<version>.tar.gz.sha256`
- `artifacts/installers/dotnetcloud-desktop-client-win-x64-<version>.zip.sha256`
- `artifacts/installers/dotnetcloud-sync-tray-win-x64-<version>.msix.sha256`

---

## Account Setup

### Adding Your First Account

1. **Start SyncTray** — it will display a tray icon
2. **Right-click the tray icon** → click **"Settings..."**
3. In the Settings window, click **"Connect"**
4. Enter your DotNetCloud server URL (e.g., `https://cloud.example.com`)
5. Your default web browser will open for authentication
6. Log in with your DotNetCloud credentials
7. After successful login, the browser will redirect back and the account will be added
8. Choose a local folder for syncing (default: `~/synctray`, i.e. `%USERPROFILE%\synctray` on Windows)
9. **First-time setup only:** choose a **Sync mode** in the sign-in dialog:
   - **Physical sync** (default) — all files are downloaded to this device.
   - **Virtual sync** — files on demand: placeholders are shown and content is downloaded when a
     file is opened. Requires Windows Cloud Filter or Linux FUSE; the option is disabled with a
     note when virtual sync is not available on the device.
10. Finish the sign-in dialog — syncing begins automatically

The sync mode can be changed later in **Settings → General → Storage Mode**; changing it requires
a client restart.

> **Virtual → Physical switch:** when you switch from Virtual sync back to Physical sync, any
> cloud-only placeholders are re-downloaded on the next sync pass instead of being treated as
> local deletions. Your server files are not removed.

### Current Account Limit

The current desktop client supports **one account per OS user install**.

If you need to connect this machine to a different DotNetCloud server today:

1. Open **Settings** → **Accounts**
2. Remove the existing account
3. Add the new server account

If multiple people share the same machine, use separate OS user accounts so each person has their own SyncTray, tokens, and sync folder.

### Removing an Account

1. Open **Settings** → **Accounts** tab
2. Select the account to remove
3. Click **"Remove Account"**

Synced files on disk are left in place; the client deletes the account's sync state and tokens.

---

## Selective Sync

Not all folders need to be synced. To configure selective sync:

1. Open **Settings** → **Accounts** tab
2. Click **"Choose Folders"** on the sync folder row
3. A folder tree shows all server-side folders with checkboxes
4. Uncheck folders you do not want synced locally
5. Confirm

Excluded folders remain on the server but are not downloaded or monitored locally.

---

## General Settings

| Setting | Description | Default |
|---|---|---|
| **Start on login** | Auto-start SyncTray when you log in | Disabled |
| **Mute chat notifications** | Suppress chat notifications from the tray app | Off |
| **Storage mode** | Physical (download all files) or Virtual (files on demand) | Physical |
| **Local cache size** | Cache size limit | Client default |
| **Upload bandwidth limit** | Max upload speed in KB/s (0 = unlimited) | 0 |
| **Download bandwidth limit** | Max download speed in KB/s (0 = unlimited) | 0 |
| **Folder size limit** | Maximum size of the sync folder | Client default |

The General tab does not expose a full-scan interval or per-notification preferences.

---

## Sync Folder Location

By default, each account syncs to a folder under your home directory:

| Platform | Default Path |
|---|---|
| Windows | `%USERPROFILE%\synctray` |
| Linux | `~/synctray` |

You can add or change folders from **Settings** → **Accounts** using **Add Folder** / **Choose Folders**.

### Virtual Sync With Multiple Folders

Virtual sync applies to **every** synced folder of the account. Each folder gets its own virtual
root — a separate FUSE mount on Linux or a separate Cloud Filter sync root on Windows — and
files in every folder show as placeholders until opened. Use **Add Folder** as usual; overlapping
or nested sync folders remain rejected (a FUSE mount cannot be nested inside another mount).

---

## Verifying Sync Status

- **Tray icon** shows overall status (idle, syncing, error, offline)
- **Tooltip** shows summary (e.g., "3 files syncing, 8.2 GB used")
- **Context menu** → **"Sync now"** forces an immediate sync pass
- **Settings** → **Accounts** shows per-account sync status

---

## Next Steps

- [Troubleshooting](TROUBLESHOOTING.md) — common issues and fixes
- [Sync Protocol Details](SYNC_PROTOCOL.md) — how sync works under the hood
