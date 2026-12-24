# Admin CLI Page — Implementation Plan

**Status:** implemented 2026-12-24 (build + CLI tests 287/287 + server tests 2102/2102 green)
**Branch:** `feature/admin-cli`
**Date:** 2026-12-23 (updated 2026-12-24)

## 1. Goal

Add **`dncc`** (DotNetCloud Console Command) — an admin-only web console at **`/admin/cli`** that
lets a logged-in administrator run DotNetCloud CLI commands from the browser — modelled on
Nextcloud's `occweb` app (internal code namespace/config stays `AdminCli`; user-facing branding,
nav entry, page title and prompt use **dncc**):

- browse available commands (grouped, with descriptions and common argument forms),
- run commands in a terminal-style console, including commands that ask interactive questions
  (confirmations, prompts, choice menus),
- see live output and exit status,
- every command is audited; destructive commands require confirmation; the whole feature can be
  disabled with a server setting.

The browser never gets shell access. The server spawns the **`dotnetcloud` CLI binary** directly
(no shell) with a server-side allowlist and argument policy.

### 1.1 Why this works here (vs. Nextcloud OCCWeb) — C#/.NET, not PHP

Nextcloud's `occweb` (Adphi/occweb, archived) hit hard limits that come from PHP, not from the idea.
The author's own account (README + nextcloud/server#16726, Aug 2024) lists them:

- PHP has no native concurrency/async I/O; each request occupies a PHP-FPM worker until it finishes.
- The PHP request router cannot perform the HTTP → WebSocket protocol upgrade, so real-time streaming
  needed a separate daemon (`notify_push` in Rust) plus reverse-proxy changes.
- Long-running `occ` tasks hit PHP execution / proxy timeouts, block workers and can end mid-way —
  “serious alterations of voluminous instances”; big `occ files:scan` runs simply time out and fail.
- The only workaround was polling (simulated real-time) — never a true interactive terminal.

DotNetCloud is C#/.NET end-to-end, so the capabilities Adphi lacked are native to the stack rather
than bolted on:

- **Real async, no extra dependency.** ASP.NET Core / .NET has native async I/O and Kestrel streams
  responses (SSE and WebSockets) natively. The repo already streams SSE from controllers
  (`SyncController.StreamAsync`, `AiChatController`, consumed in the UI through a small vanilla-JS
  fetch pump — `ModuleStreamClient`/`dncModuleFrame.js`). The Admin CLI uses the same proven
  **REST + SSE** pattern, so there is no `notify_push`-style sidecar and no new browser package.
- **Commands are detached from the HTTP request.** The CLI process is owned by a singleton
  `AdminCliSessionManager` and its I/O loops run as async tasks (`ReadAsync` + `Channel<T>`). No
  HTTP/framework worker is held open, so commands like migration, module install, full-text reindex,
  backup, or a Files re-scan can run for minutes/hours without timing out. Disconnecting or
  refreshing the browser does **not** kill the process — the client re-attaches and replays buffered
  output.
- **Concurrent, scalable sessions.** Many admins/sessions run independently on the thread pool with
  async I/O; one slow command cannot block the server. Session lifetime is owned by the singleton
  manager, not by the SSE stream — closing the browser tab only drops a reader.
- **True interactive prompts.** Server streams stdout/stderr as it is produced (no request/response
  buffering) and forwards typed input lines to stdin while the command is still running, covering
  confirmations, choice menus, and password prompts.
- **Cancellation and lifecycle.** Clean `CancellationToken`-driven process-tree termination, idle vs.
  run-time limits, and graceful cleanup on logout/shutdown.
- **Durable output for long tasks.** A per-session output ring buffer supports reconnect replay; full
  output is also written to a rotating server log file so a long task's output is not lost when the
  browser buffer is trimmed or the connection drops.

### 1.2 Nextcloud/PHP failure modes — proof they cannot occur here

Each problem from the OCCWeb write-up / issue #16726 is mapped to the specific mechanism that makes
it impossible in this design, plus the test/guard that verifies it.

| # | Nextcloud/PHP failure | DotNetCloud mechanism | Guard / test |
| --- | --- | --- | --- |
| 1 | Long command times out and dies with the request | Process owned by singleton `AdminCliSessionManager`; `POST sessions` returns immediately; the SSE stream is the only long-lived request and it is not the process owner | Test: start returns before child exits; long-run integration past request lifetime; `MaxRuntimeMinutes` defaults to unlimited |
| 2 | PHP-FPM worker pool exhausted by blocking command | No request thread/worker held; all child I/O is `ReadAsync`/`WaitForExitAsync`/`WriteLineAsync` on async tasks | Async-discipline rule below; concurrency test with multiple simultaneous sessions |
| 3 | Router can't do WebSocket upgrade → Rust daemon + proxy rework | SSE (`text/event-stream`) streams natively from ASP.NET Core controllers, no WebSocket upgrade needed; existing `/api` SSE endpoints already work through the documented nginx/Apache/IIS setups (`proxy_buffering off`, streaming precedent) | SSE stream endpoint tested through reverse proxy; server sends heartbeat comment every ~15 s (`X-Accel-Buffering: no`) so `proxy_read_timeout` never idles out |
| 4 | Whole output buffered in PHP memory (`memory_limit`) | Bounded streaming chunks; ring buffer + rotating server log; response never accumulates in request memory | Test: multi-MB output completes; browser buffer capped; server memory bounded |
| 5 | Slow/stalled client blocks command output | Output pump always drains child pipes into ring buffer + log; the SSE writer is best-effort from a bounded queue. If the client can't keep up it is detached/slow-stream aborted, child keeps running and output keeps being recorded | Test: simulated slow/disconnected SSE client does not stall or kill child; reattach replays missed lines |
| 6 | No way to send input to a running command (polling hack) | Persistent stdin pipe + `POST sessions/{id}/input`; prompt detection on partial line | Test: interactive child — prompt appears, line sent, child continues |
| 7 | Disconnect kills job / loses exit status | Session state, final exit code and audit entry are owned by the manager, independent of the connection | Test: disconnect mid-run → process finishes → audit written → `GET sessions/current` returns final state + exit code |
| 8 | Concurrent commands race / alter large instances | One running command per admin enforced; global `MaxConcurrentSessions`; allowlist + risk classification; confirmation token for destructive commands; audit | Policy/session tests; destructive command rejected without valid token |
| 9 | Host PHP config (`disable_functions`, `open_basedir`) blocks spawn | Explicit `ProcessStartInfo` (fixed `CliPath`, `ArgumentList`, env allowlist, `UseShellExecute=false`); permissions documented for the service user | Startup warning when CLI binary missing/not executable; path-containment tests |
| 10 | Orphan processes / no reliable cancellation | `CancellationToken` + process-tree kill on `Cancel`, `Close`, idle timeout, logout, shutdown | Test: cancel kills child + descendants; manager registry empty afterwards |
| 11 | Proxy cuts idle streaming connection | SSE heartbeat (`: ping`) every ~15 s resets proxy read timers on the existing `/api` route; client auto-reconnects the stream with `afterSeq`; child process unaffected | Deployment doc check (§10); reconnect test replays missed output |
| 12 | No audit trail | `IAuditLogger` written on start, rejection, and finish independent of client connection | Controller/manager tests assert entries on accept, reject, and post-disconnect completion |

**Async-discipline rules for `AdminCli/**` (enforced in review + grep test):**

- No `.Result`, `.Wait()`, `.GetAwaiter().GetResult()`, or `Thread.Sleep` on request/stream/process paths.
- Use `ReadAsync`, `WaitForExitAsync`, `WriteLineAsync`; child output pump never awaits a client send
  before draining the next chunk (ring buffer + log are the source of truth).
- Every long-running loop takes a `CancellationToken` from session lifetime.
- Child pipes are always drained to completion; a dead/slow browser only detaches a consumer.

## 2. Non-goals (v1)

- No arbitrary OS shell (`bash`, `cmd`, `powershell`) and no free-form command execution outside
  the allowlist.
- No PTY/ConPTY full-screen terminal emulation (no `top`/`nano`-style TUIs, arrow-key menus).
  Interactive **line-based** prompts are supported. (See §5.)
- No multi-command pipelines, redirection, `&&`/`|`, or environment-variable expansion.
- No user-management commands that the CLI does not provide today (users stay in the web admin UI);
  the catalog mirrors what the CLI actually exposes.
- No npm packages / JS terminal emulator dependency (repo rule: npm only for the browser extension).
  The console is Blazor markup + CSS plus one vanilla-JS fetch-stream pump (same approach as
  `dncModuleFrame.js`), needed because Blazor WebAssembly `HttpClient` cannot stream a response body.

## 3. UX

### Page layout (`/admin/cli`, terminal styling)

```
┌──────────────────────────────────────────────────────────────────────┐
│ Admin CLI                              [Enabled]  [End Session]       │
│ Run DotNetCloud CLI commands. All commands are audited.              │
├───────────────┬──────────────────────────────────────────────────────┤
│ Command       │  ┌────────────────────────────────────────────────┐  │
│ browser       │  │ dark terminal output pane                       │  │
│ (search box,  │  │ dotnetcloud > module list                      │  │
│  grouped list,│  │ ✓ Installed modules ...                        │  │
│  arg forms)   │  │ dotnetcloud > ...                              │  │
│               │  └────────────────────────────────────────────────┘  │
│               │  [ dotnetcloud > _______________________ ] [Send]   │
│               │  [ Send Input ]  [Cancel]   session: idle/running    │
│               │  Recent commands: (click to re-fill)                 │
└───────────────┴──────────────────────────────────────────────────────┘
```

- **Command browser** — server-provided catalog grouped by area (System, Modules, Maintenance,
  Data & Files, Diagnostics). Each entry shows description, usage, risk badge
  (read-only / changes state / destructive) and generates a fill-in line for the prompt input.
- **Terminal pane** — monospace, dark, scrollback, streams output live (stdout + stderr).
  Basic ANSI SGR colors are rendered via a small server-side ANSI tokenizer that emits safe
  segments (text + color class); Blazor renders text nodes / CSS classes, never raw HTML or
  `MarkupString`.
- **Command line** — single input at the bottom. While a command is running the user types answers
  to its prompts and presses Enter/Send; server writes the line to the child process stdin. When no
  command is running, pressing Enter on an empty prompt prints the list of all available commands
  (grouped, with one-line descriptions and risk badges) into the terminal pane.
- **Help** — the console handles `help`, `help <command>` (e.g. `help module install`),
  `<command> --help` and `-h` locally from the catalog without spawning the CLI: it prints the
  command description, usage line, allowed options/arguments, risk level and examples. A `help`
  with no argument is equivalent to the empty-Enter command list.
- **Session controls** — `End Session` (kills the running process), `Clear console`,
  status indicator (`idle`, `running`, `waiting for input`, `disconnected — command still running`).
- **Reattach** — refreshing or reopening `/admin/cli` re-attaches to a still-running command, replays
  buffered output, and continues streaming. Long tasks are never cancelled by a page navigation.
- **History** — arrow-up/down over the last commands, backed by a per-admin server-side history
  table (shown on the page as recent commands with exit status; click to re-fill).
- **Confirmation** — destructive commands open a modal that names the exact command and requires an
  explicit confirm; the server also demands a one-time confirmation token.
- **Disabled / unavailable state** — when the feature flag is off, the page shows “Admin CLI is
  disabled” and the API returns `404`. If enabled but the CLI binary is missing/not executable
  (dev box, container image without CLI), the page shows “CLI binary not available” with the
  resolved path and the API reports `available: false`.
- **Nav entry** — `dncc` in `AdminNavCatalog` (`/admin/cli`, Material icon `terminal`); page title
  “dncc — DotNetCloud Console Command”; terminal prompt reads `dncc >`.

## 4. Architecture

```
Browser (/admin/cli)
   │  SSE GET /api/v1/core/admin/cli/sessions/{id}/stream   (output pushes)
   │  HTTPS POST /api/v1/core/admin/cli/sessions...          (start / input / cancel / close)
   ▼
Core.Server  AdminCliController (REST + SSE) + AdminCliSessionManager
   │
   ▼
AdminCliProcessRunner
   │  ProcessStartInfo(UseShellExecute=false, ArgumentList, env allowlist)
   ▼
dotnetcloud CLI binary (/opt/dotnetcloud/dotnetcloud, or AdminCli:CliPath)
```

### 4.1 Server components (`DotNetCloud.Core.Server`)

| File | Responsibility |
| --- | --- |
| `AdminCli/AdminCliOptions.cs` | Config binding for `AdminCli` section: `Enabled` (default `true`), `CliPath`, `ConfigDir`, `AllowedCommands`, `AllowedPathRoots` (backup/restore/export/import roots), `MaxRuntimeMinutes` (0 = unlimited), `IdleTimeoutMinutes`, `OutputRingBufferBytes`, `OutputLogDirectory`, `MaxConcurrentSessions`, `HistoryMaxEntries`. |
| `AdminCli/AdminCliCommandCatalog.cs` | Static allowlist of command paths + metadata: `Path` (e.g. `module list`), usage, description, category, risk (`ReadOnly`/`Mutating`/`Destructive`), allowed options/arguments, examples, interactive flag, and the rendered help text used for `help <command>` / empty-Enter listings. Mirrors the actual CLI commands (§6). |
| `AdminCli/AdminCliCommandPolicy.cs` | Parses a command line into tokens, resolves it against the catalog, rejects unknown commands/options/arguments, classifies risk, returns a normalized command (`dotnetcloud` + args) or an error. No shell metacharacter parsing — tokens are passed via `ArgumentList`. |
| `AdminCli/AdminCliProcessRunner.cs` | Starts the CLI with redirected stdin/stdout/stderr, restricted env; async read loops → bounded `Channel`; writes input lines to stdin; kills the process tree on cancel/idle timeout; mirrors cleaned output to the rotating server log file. |
| `AdminCli/AdminCliSessionManager.cs` | Singleton registry of active sessions (keyed by admin user id): owns processes independently of HTTP/SSE connections, one *running* command per admin, global concurrency limit, per-session ring buffer with sequence numbers for reconnect replay, idle/runtime timeouts, cleanup on logout/shutdown. Keeps a **finished** session (ring buffer + exit code) for reattach until dismissed/next start/TTL. Must resolve scoped services (`CoreDbContext`, `IAuditLogger`) via `IServiceScopeFactory`, never constructor-injected scoped services (same singleton trap noted for `PresenceService`). |
| `AdminCli/AdminCliConfirmationService.cs` | Short-lived single-use token for `Destructive` commands, bound to admin user + normalized command, issued by `POST .../cli/confirm`. |
| `AdminCli/AdminCliOutputSanitizer.cs` | Parses child output into safe segments: allowed SGR color codes → color class tokens, all other ANSI/control sequences stripped (prevents log-forging-style tricks / broken markup); enforces output byte cap with truncation marker. |
| `Controllers/AdminCliController.cs` | `[Authorize(Policy = RequireAdmin)]`, route `api/v1/core/admin/cli`, responses use the repo's `{ success, data }` envelope (SSE stream excepted): `GET catalog`, `GET availability`, `POST confirm`, `GET history`, `DELETE history`, `POST sessions` (start — returns immediately with `sessionId`), `GET sessions/current` (reattach state, including a finished session awaiting dismissal), `GET sessions/{id}/stream?afterSeq=N` (SSE: `output`, `prompt`, `exited`, `status` events + `: ping` heartbeat every ~15 s, `X-Accel-Buffering: no`, flush per batch), `POST sessions/{id}/input`, `POST sessions/{id}/cancel`, `POST sessions/{id}/close`. Every method verifies the session belongs to the calling admin; one active SSE reader per session (a new stream supersedes the old). All state-changing actions are POST (no GET side effects); CSRF posture matches existing cookie-auth controllers. |
| `AdminCli/AdminCliHistoryService.cs` + `Core.Data` entity `AdminCliHistoryEntry` | Persists per-admin command history (command line, risk, started/finished timestamps, exit code, duration) with retention cap per admin; new EF Core migration for PostgreSQL + SQL Server. FK to the user with cascade delete, plus a `UserDeletedEvent` subscriber that kills that admin's running session and clears history. On startup, history rows with no `FinishedAtUtc` are marked interrupted (server crashed/restarted; systemd's default `KillMode=control-group` kills child processes on unit stop). |
| `Services/AuditLogService` usage | Every accepted command writes an `AuditLog` entry (admin caller, sanitized command + args, outcome/exit code, duration). Password-like inputs are never logged. |

DI + config wiring in `Program.cs` / `AdminCliServiceExtensions.cs`; feature disabled ⇒ controller
returns 404. No SignalR hub is added — the web UI has no SignalR client (existing realtime is a
server-circuit loopback connection) and Blazor WASM `HttpClient` cannot stream response bodies;
SSE + REST avoids both problems and the new-package dependency.

### 4.2 CLI prerequisites (`DotNetCloud.CLI`)

These are required because the CLI is spawned by the server process (not an operator terminal):

1. **Never re-exec through `sudo` in web-console mode.** `Program.Main` currently calls
   `SudoHelper.ReExecWithSudo` for most commands. Add an escape hatch: when
   `DOTNETCLOUD_NO_SUDO=1` (or `--no-sudo`) is set, skip the sudo re-exec and run in-process. The
   web console sets this env var. Commands that genuinely need root (service start/stop/restart,
   cert-renew, system paths) are marked restricted in the catalog and return a clear message instead
   of trying to elevate.
2. **Works with redirected stdin.** `ConsoleOutput.PromptPassword` uses `Console.ReadKey`, which
   throws when input is redirected. Change it to fall back to `Console.ReadLine()` (masked/unechoed by
   nature of the pipe) when `Console.IsInputRedirected` is true. Line-based prompts
   (`Prompt`, `PromptConfirm`, `PromptChoice`) already use `Console.ReadLine`.
3. **Non-interactive guard for wizards.** `setup` is excluded from the catalog entirely; other
   commands must not block waiting for a TTY.
4. **Stable exit codes** (already present) and flush stdout/stderr before exit so the final lines
   are not lost when the pipe closes.
5. **ANSI colors under redirected stdout.** Verify whether `Console.ForegroundColor` emits SGR
   codes when stdout is a pipe on Linux/Windows. If the console layer suppresses them on
   redirection, add an explicit force-color path (`DOTNETCLOUD_FORCE_COLOR=1` or `--color=always`)
   so the web console actually receives the SGR sequences the ANSI tokenizer expects.
6. **Exit-flush:** ensure `Console.Out`/`Console.Error` are flushed before process exit.
7. **UTF-8 output when redirected.** The CLI prints box-drawing/`✓`/`⚠` glyphs; on Windows a
   redirected stdout can inherit an OEM code page and mangle them. Set `Console.OutputEncoding =
   new UTF8Encoding(false)` when `Console.IsOutputRedirected` (and decode stdout/stderr as UTF-8 in
   `AdminCliProcessRunner` with `StandardOutputEncoding`/`StandardErrorEncoding`).
8. Tests for (1), (2), (5) and (7).

### 4.2.1 Runtime environment & permissions the spawned CLI needs

- **Directory env must be forwarded** (the server's systemd unit sets these; an allowlist that drops
  them makes the CLI resolve wrong/default paths): `DOTNETCLOUD_CONFIG_DIR`, `DOTNETCLOUD_DATA_DIR`,
  `DOTNETCLOUD_LOG_DIR`, `DOTNETCLOUD_MODULES_DIR`, `DOTNETCLOUD_INSTALL_DIR` (if set), plus
  `DOTNET_ROOT`, `PATH`, `HOME`/`USERPROFILE`, temp dir vars, and on Windows `ProgramData`.
- **Working directory:** set to the CLI install directory (e.g. `/opt/dotnetcloud`), with the CLI
  path resolved from `AdminCli:CliPath` and validated with `Path.GetFullPath` + containment guard.
- **Systemd sandbox:** the generated unit runs the server as the `dotnetcloud` service user with
  `NoNewPrivileges=true`, `ProtectSystem=strict`, `ProtectHome=true`, `PrivateTmp=true` and
  `ReadWritePaths={DataDir} {LogDir} {RunDir} {ConfigDir} {InstallDir}/modules`. A child CLI inherits
  that sandbox, so every allowlisted command must work as this user inside those writable paths
  (config, data incl. `/var/lib/dotnetcloud/backups`, logs, modules). Commands needing writes
  elsewhere stay excluded. Add a live verification step under the real unit; surface clear errors
  when the CLI reports permission denied.
- **Availability check:** on startup and on `GET availability`, resolve/validate the CLI binary
  (exists, executable, regular file). Missing binary (dev checkout, Docker/Helm image without CLI)
  is a reported unavailable state, not a crash.
- **Windows parity:** on Windows `SudoHelper.IsRunningAsRoot()` is already true (no elevation),
  default `CliPath` must resolve to the sibling `dotnetcloud.exe` (or `AdminCli:CliPath`), and the
  service account must have the same config/data/modules write permissions. Verify on both
  platforms or document Windows as config-required.

### 4.2.2 Cross-platform requirements (Windows + Linux)

The feature ships on both installation types; every path/process detail must pick the right OS
behaviour:

- **CLI binary resolution:** `AdminCli:CliPath` if set; else Linux `/opt/dotnetcloud/dotnetcloud`;
  else Windows `<install root>\dotnetcloud.exe` resolved relative to the server directory
  (`AppContext.BaseDirectory` = `<install>\server`, sibling `..\dotnetcloud.exe`). Validate with
  `Path.GetFullPath` + containment/regular-file checks.
- **Config/data dirs:** forward the server's `DOTNETCLOUD_CONFIG_DIR`/`DATA_DIR`/`LOG_DIR`/
  `MODULES_DIR`/`INSTALL_DIR` when present; if `AdminCli:ConfigDir` is set, also pass
  `--config-dir <dir>` so the CLI does not fall back to a user-local `%APPDATA%\dotnetcloud`
  directory on Windows. Windows services must set the same env vars the Linux systemd unit sets.
- **Process spawning/termination:** `UseShellExecute=false`, `CreateNoWindow=true`; cancellation:
  Linux SIGTERM → grace → `Process.Kill(entireProcessTree: true)`; Windows console apps have no
  window, so send close/CTRL break if possible then `Kill(entireProcessTree: true)`. Never rely on
  POSIX signals on Windows or `CloseMainWindow` alone on Linux.
- **Path validation:** `Path.GetFullPath` + directory-boundary containment guard using
  `StringComparison.OrdinalIgnoreCase` on Windows and `Ordinal` on Linux; reject device/UNC paths
  (`\\?\`, `\\.\`) and alternate data stream syntax (`file:stream`) on Windows; normalize separators.
- **Path-valued args:** Windows drive letters and backslashes parse differently — tokenization must
  not treat `\` as an escape and must keep `C:\path with spaces` intact (ArgumentList, no shell).
- **Encoding/colors:** both OSes write UTF-8 when redirected (CLI sets `Console.OutputEncoding`),
  and `ConsoleOutput` emits ANSI SGR when stdout is redirected so the server's ANSI tokenizer gets
  colors on both platforms.
- **Privilege model:** Linux may re-exec via sudo in a normal terminal, but the web console sets
  `DOTNETCLOUD_NO_SUDO=1` and runs as the service user inside the systemd sandbox
  (`ProtectSystem=strict`, `ReadWritePaths`); Windows runs as the service/app-pool identity — no
  elevation. Every allowlisted command must be verified under that account on both OSes.
- **Tests:** unit tests for binary/path resolution and path-containment use OS-appropriate
  separators (`Path.Combine`, `Path.DirectorySeparatorChar`); process-runner tests run a tiny
  cross-platform child (`dotnet` echo/read loop or the test host itself), not `bash`/`cmd`.
- **Deployment docs:** `docs/admin/server/INSTALLATION.md` (Linux) and the Windows service section
  both note `AdminCli` config (`Enabled`, `CliPath`, `AllowedPathRoots`) and that the service
  account needs read/execute on `CliPath` and read/write on config/data/log/modules/backup dirs.

### 4.3 UI components (`DotNetCloud.UI.Web.Client`)

| File | Responsibility |
| --- | --- |
| `Pages/Admin/Cli.razor` | Markup only: header, command browser, terminal pane, input, session buttons, confirm dialog. |
| `Pages/Admin/Cli.razor.cs` | Loads catalog (`DotNetCloudApiClient.GetAdminCliCatalogAsync`), drives the SSE stream via the JS stream pump (`AdminCliStreamClient`), output segments (bounded buffer), input handling (including empty-Enter command list and local `help` / `help <command>` rendering), server-side history, confirmation token flow, reattach on mount (`GET sessions/current`). |
| `Pages/Admin/Cli.razor.css` | Scoped terminal styling (dark pane, monospace, risk badges, responsive split layout, ANSI CSS classes). |
| `Services/AdminCliDtos.cs` | Catalog entry / availability / confirm / start / input / history DTOs. |
| `Services/AdminCliStreamClient.cs` + `UI.Web/wwwroot/js/admin-cli-stream.js` | Vanilla-JS `fetch` SSE pump (same pattern as `ModuleStreamClient`/`dncModuleFrame.js`) because Blazor WASM `HttpClient` cannot stream a response; starts `GET .../stream?afterSeq=N`, raises each `data:` payload to C#, reconnects with last sequence on transient failure, stops on dispose. No npm dependency. |
| `Services/DotNetCloudApiClient.cs` | New methods for catalog/availability/confirm/history/start/input/cancel/close/current. |
| `UI.Web/Components/App.razor` | Add `<script src="_content/DotNetCloud.UI.Web/js/admin-cli-stream.js?v=…">` following the existing script-tag convention (CSP `connect-src 'self'` already permits the same-origin SSE fetch). |
| DI registration | Register `AdminCliStreamClient` (and any new UI services) in **both** `Core.Server/Program.cs` (server-interactive render) and `DotNetCloud.UI.Web.Client/Program.cs` (WebAssembly render), same as `ToastService`/`DotNetCloudApiClient`. |
| `UI.Web/Services/AdminNavCatalog.cs` | Add `new("dncc", "/admin/cli", Icon: "terminal", Title: "DotNetCloud Console Command")` (alphabetical order preserved). |
| `UI.Shared/Components/DataDisplay/MaterialSvgIcons.cs` | Add `terminal` path if missing. |

Follows repo rules: no `@code` or `<style>` in `.razor`, single-declaration inline styles only,
`MaterialIcon` for all icons, no raw HTML from process output.

## 5. Interactive I/O model (true async, long-running)

- **Transport:** **REST for actions + SSE for the output stream.** Actions (`start`, `input`,
  `cancel`, `close`) are ordinary authenticated `POST`s; output is a long-lived
  `GET .../sessions/{id}/stream?afterSeq=N` `text/event-stream` response written with
  `Response.Body.WriteAsync` in an async loop. No polling, no WebSocket upgrade dependency, and no
  request ever waits on the child process. SSE already works in this repo (Files sync stream, AI
  chat stream).
- **Session = one running CLI process, owned by a singleton manager** (not by an HTTP/SSE
  connection). The console is line-oriented:
  - `POST sessions` spawns `dotnetcloud <args>` with redirected pipes, returns `201` with
    `{ sessionId, seq }` immediately; the process outlives any single HTTP or SSE connection.
  - Output is read asynchronously (`ReadAsync` loops feeding a stream pump), never blocking a thread,
    and forwarded in batches (≤ 100 ms / ≤ 4 KB).
  - **Output pump decoupled from the client:** the read loop always drains stdout/stderr into the
    session ring buffer (default 256 KB) and the rotating server log file; attached SSE readers get
    events from the buffer by sequence number. A slow or disconnected browser is detached (stream
    aborted / client reconnects) — it can never block the child process (pipe backpressure) or cause
    output loss.
  - Every output event carries a monotonic sequence number. On reload/reconnect the page reads
    `GET sessions/current` and opens the stream with `?afterSeq=<last>` to replay everything it
    missed; the page shows “command still running” and reconnects to it.
  - The UI shows `waiting for input` when the process has produced a partial line (no trailing
    newline) and has been idle for ~300 ms — enough to detect `Prompt`, `PromptConfirm`, and
    `PromptChoice` prompts written with `Console.Write`.
  - The user types a line; `POST sessions/{id}/input` writes `text + "\n"` to child stdin while the
    process runs. Works for `y`/`n`, choice numbers, free text, and empty Enter (defaults). While a
    prompt is active, empty Enter and `help` are forwarded to the CLI as input — the command-list /
    `help` shortcuts only apply when no command is running.
  - Password-like prompts mask the UI input; interactive inputs are never stored in history, audit or
    logs (only the validated command line is).
  - `POST sessions/{id}/cancel` asks the CLI to stop gracefully (SIGTERM / `CloseMainWindow`),
    waits a short grace period (e.g. 5 s), then kills the process tree via `CancellationToken` and
    reports the final exit status — avoids leaving half-written archives on kill.
- **Long-running tasks:** no short request timeout. Separate limits:
  - **Idle timeout** (waiting for input with no activity): default 30 min, configurable
    (`IdleTimeoutMinutes`).
  - **Max runtime:** default **unlimited** (`MaxRuntimeMinutes = 0`) so full re-scans/backups can
    finish; optional hard cap can be set in config.
  - **Output cap:** browser ring buffer trims old lines (with a “earlier output trimmed” marker) while
    the full cleaned output is written to a rotating server-side log file (`LogDir/admin-cli/*.log`,
    default under the writable log directory, rotation by day/size with bounded retention, file mode
    0600) so nothing is lost.
  - Commands that emit unbounded output (`logs --follow`, future long tasks) are supported as
    streaming sessions until cancelled or the client closes them.
- **SSE keep-alive:** `: ping` comment every ~15 s (resets reverse-proxy read timeouts); response
  sets `Cache-Control: no-cache`, `X-Accel-Buffering: no`; disconnect is detected via
  `HttpContext.RequestAborted` and only removes the reader, never the session.
- **Concurrency:** one running command per admin (new start is rejected while one runs; a finished
  command frees the slot); `MaxConcurrentSessions` (default 4) across all admins, configurable.
- **Finished sessions:** once the process exits, its ring buffer + exit code stay attachable for a
  retention window (until the admin starts a new command, dismisses it, or a TTL expires) so a
  reload/reconnect after completion still shows the full result; the DB history row is the durable
  summary.
- **Cleanup:** on `Close`/`Cancel`/timeout kill the process tree; on stream disconnect the process
  keeps running (client can reattach); on admin logout, account deletion, application shutdown
  (`IHostApplicationLifetime`), or idle expiration the manager kills remaining processes it owns.
- **API/event contract:**
  - `POST sessions {command, confirmToken?}` → `{sessionId, seq}`
  - `GET sessions/current` → running/finished session summary (id, command, state, lastSeq, exitCode)
  - `GET sessions/{id}/stream?afterSeq=N` → SSE events: `output` `{seq, stream, segments[]}`,
    `prompt` `{seq}`, `status` `{state}`, `exited` `{seq, exitCode, durationMs}`, `error` `{code, message}`
  - `POST sessions/{id}/input {text}`, `POST sessions/{id}/cancel`, `POST sessions/{id}/close`

## 6. Command allowlist (initial default)

Catalog mirrors the CLI (`src/CLI/DotNetCloud.CLI/Program.cs`). Risk levels drive UI badges,
confirmation tokens, and audit entries.

| Command | Risk | Notes |
| --- | --- | --- |
| `version` | ReadOnly | Version info. |
| `status` | ReadOnly | Service/module status (no systemctl dependency). |
| `logs`, `logs --follow` | ReadOnly | Log viewer; `--follow` is a long-running streaming session, cancellable. |
| `module list`, `module info <id>`, `module verify <package> [--signature <sig>] [--key <file>] [--key-file <file>]` | ReadOnly | Discovery + verification. |
| `component status <name>` | ReadOnly | Component status. |
| `data-store status` | ReadOnly | Isolated schemas/principals overview. |
| `files default-content status`, `... validate` | ReadOnly | Template state. |
| `backup manifest` | ReadOnly | Write a storage-blob manifest (path restricted to `AllowedPathRoots`). |
| `module start|stop|restart <id>` | Mutating | Confirmation optional (state change, reversible). |
| `module install [<id>] [--file <pkg>] [--from-feed|--from-store] [--yes]`, `module rollback <id>`, `module uninstall <id> [--destroy-data]` | Mutating / Destructive | `uninstall` is Destructive; requires token. Path args restricted to `AllowedPathRoots`. |
| `component restart <name>` | Mutating | |
| `data-store provision|rotate <id>` | Mutating | |
| `data-store destroy <id>` | Destructive | Requires token + typed confirmation. |
| `files default-content reconcile|seed-defaults|sync-seed` | Mutating / Destructive | |
| `backup` (create) | Mutating | Paths/config from CLI defaults. |
| `backup restore <file>`, `restore <file>` | **Destructive** | Requires token; path restricted to `AllowedPathRoots`. |
| `migrate` | Mutating | DB migration from web; allowlisted (decision 2). |
| `update`, `cert-renew` | Destructive / Restricted | Disabled by default — system-level, needs root outside the service sandbox. |
| `setup`, `start`, `stop`, `restart` | **Excluded** | Interactive wizard / service lifecycle (systemd). |
| `module dev`, `module keygen`, `module pack`, `module feed` | **Excluded** | Development/packaging tools. |

- Rules are data (`AllowedCommands` in config can narrow, never widen beyond the built-in catalog).
- **Console pseudo-commands** (handled client/server-side from the catalog, never spawned or
  audited as CLI runs): empty input + Enter → list all available commands; `help` → same list;
  `help <command…>` / `<command…> --help` / `<command…> -h` → detailed help for that catalog entry
  (description, usage, options/arguments, risk, examples); unknown help topic → suggestions.
- Free-form typing is validated against the catalog before spawn: unknown command → error shown in
  terminal, nothing spawned.
- Argument validation: options must be declared in the catalog entry; positional args must match the
  entry's schema; every path-valued argument (`backup`/`restore` position, `--output`, `--file`,
  `--signature`, `--key`, `--key-file`, `--storage-root`, default-content `export`/`import` paths)
  is restricted to configured directories (`AdminCli:AllowedPathRoots`; defaults to the configured
  backup directory under `DATA_DIR` plus any explicitly configured roots, validated with
  `Path.GetFullPath` + non-weak containment guard).
- Flag matrix per command is documented in the catalog and unit-tested against the real CLI command
  tree (option names/aliases verified in §4.1 catalog tests).
- `module install`/`backup restore` default to interactive prompts; the web console leaves them
  interactive (no forced `--yes`) so the confirmation flow is visible, and the server's own
  confirmation token gates the start.

## 7. Security controls

1. **Authorization:** every page, controller action, and SSE stream endpoint requires
   `AuthorizationPolicies.RequireAdmin`; session endpoints additionally check the session belongs to
   the calling admin. Non-admins get 403/404 and never see the nav entry.
2. **Feature flag:** `AdminCli:Enabled` (appsettings `"AdminCli": { "Enabled": true }`, env
   `AdminCli__Enabled=false` to turn off). Default **on** — admins can disable via config.
   Disabled ⇒ 404 on API, stream/actions rejected, page shows disabled notice.
3. **No shell:** `ProcessStartInfo.UseShellExecute=false`; arguments via `ArgumentList`,
   executable path resolved from config (cannot be user-supplied), working directory = CLI install
   dir, environment allowlisted but including the runtime dir variables and `PATH`/`HOME`/temp vars
   (§4.2.1), `DOTNETCLOUD_NO_SUDO=1`, plus color forcing if needed.
4. **Allowlist + schema validation** before spawn; command length cap; reject NUL/control chars.
5. **Confirm destructive commands:** UI modal + server-issued single-use token (60 s TTL, bound to
   admin + normalized command). Missing/expired/wrong token ⇒ rejected, no spawn.
6. **Audit:** `IAuditLogger.LogAsync` on every spawn (accepted or rejected): admin user, sanitized
   command line, risk, outcome, exit code, duration. **Decision:** append `AuditAction.AdminCliCommand`
   at the end of the enum (persisted as `int`, so appending is backward-compatible); verify the audit
   display maps unknown/new values gracefully. Interactive stdin answers/passwords are never echoed or
   logged, and are not stored in the history table.
7. **Output sanitization:** server-side ANSI tokenizer keeps only safe SGR color codes (mapped to a
   fixed set of CSS classes), strips all other escape/control sequences, caps output size; UI renders
   text nodes + classes only (no raw HTML / `MarkupString`).
8. **Resource limits:** concurrency caps, runtime/idle timeouts, process-tree kill, max input length,
   rate limit on `Start`/`Input`.
9. **CodeQL:** path handling for `CliPath`/config dir uses `Path.GetFullPath` + non-weak containment
   guard; log sanitization via `LogSanitizer.Sanitize`; hostile-input tests for the command parser
   and sanitizer.

## 8. Data & history

- **Catalog:** static in code; exposed via `GET /api/v1/core/admin/cli/catalog`.
- **Command history:** persisted per admin in a new `AdminCliHistoryEntry` table
  (`UserId`, `CommandLine`, `Risk`, `StartedAtUtc`, `FinishedAtUtc`, `ExitCode`, `DurationMs`),
  capped at `HistoryMaxEntries` per admin (default 50, oldest pruned). Exposed via `GET/DELETE
  .../cli/history`; the page shows recent commands (click to re-fill) and arrow-up/down cycles the
  latest list. Cleared from the UI with a `Clear history` action. Writes are best-effort (history
  failure never fails a command) and use a scope created from `IServiceScopeFactory` because the
  session manager is a singleton. Only the validated command line is stored — never interactive input.
- **Audit log:** every run still writes an `AuditLog` entry (durable security record, independent of
  the UI history table).
- **New EF Core migration** adding the history table for PostgreSQL and SQL Server (plus SqlServer
  migration assembly, per repo migration workflow).

## 9. Testing

| Area | Tests (MSTest, `MethodName_Condition_ExpectedResult`) |
| --- | --- |
| CLI | `PromptPassword` uses line input when redirected; `DOTNETCLOUD_NO_SUDO=1` skips sudo re-exec; ANSI SGR output present when redirected/forced. |
| Runtime env | spawned CLI inherits `DOTNETCLOUD_CONFIG_DIR`/`DATA_DIR`/`LOG_DIR`/`MODULES_DIR`/`INSTALL_DIR`, `PATH`, `HOME`/temp; disabled when unavailable; availability reports missing/non-executable binary. |
| Command policy | allowlist accept/reject, option/arg validation, risk classification, hostile input (quotes, newlines, NUL, huge lines, `../` paths). |
| Console help / listing | empty input yields all catalog commands (grouped, sorted, complete); `help` same; `help <cmd>` / `<cmd> --help` / `-h` returns description, usage, options, risk, examples; unknown topic handled; none of these spawn the CLI or write execution audit entries; `help` works while a command is running only as input to the running command (not intercepted). |
| Output sanitizer / ANSI tokenizer | parses SGR colors to safe classes, strips non-SGR/control sequences, caps size, handles split escape sequences, hostile escapes. |
| Process runner | fake/short-lived child: stdout+stderr streamed, input forwarded, cancel kills process tree, idle timeout kill, unlimited runtime default, exit code. |
| Async / long-running guarantees | `Start` returns before child exits; child outlives request; slow/disconnected client does not stall or kill child; multi-MB output keeps memory bounded; cancel leaves no orphan process tree. |
| Confirmation service | token TTL, single use, bound to admin + command, mismatch rejected. |
| History service | entries saved on finish with exit code/duration, capped/pruned per admin, cleared by admin, scoped to own user only; deleted on user deletion; unfinished rows marked interrupted on startup. |
| Session manager | one session per admin, global cap, idle timeout, process survives SSE disconnect, reattach replays missed output by sequence, finished session stays attachable for TTL, cleanup on close/user-delete/shutdown; scoped audit/history resolved via `IServiceScopeFactory`. |
| Cancel / encoding | graceful-terminate-then-kill escalation; UTF-8 stdout/stderr decoded (box-drawing glyphs on Windows); output log rotation/permissions. |
| Static guard | grep test asserting no `.Result`/`.Wait()`/`GetAwaiter().GetResult()`/`Thread.Sleep` in `AdminCli/**`. |
| Controller / SSE | 403 for non-admin, 404 when disabled, session ownership enforced, SSE replays from `afterSeq`, heartbeat emitted, disconnect leaves process running, audit entry written on start/reject. |
| Integration (optional, skipped if binary absent) | spawn real CLI `version` and parse output. |
| Manual / live | deploy on dev server, verify `/admin/cli` as admin and non-admin, interactive confirm prompt (`restore` dry path or a test prompt command), long-running command survives page refresh and reattaches, cancel, idle timeout, disabled flag. |

Fast gate: `dotnet test tests/DotNetCloud.Core.Server.Tests/` and
`dotnet test tests/DotNetCloud.CLI.Tests/`.

## 10. Documentation & tracking

- This plan (`docs/ADMIN_CLI_PLAN.md`).
- Targeted edits to `docs/IMPLEMENTATION_CHECKLIST.md` and `docs/MASTER_PROJECT_PLAN.md` as each
  phase completes.
- Mention the endpoints and feature flag in `SECURITY.md` if it lists admin surfaces.
- Reverse-proxy docs: the SSE stream lives under `/api/...` like the existing Files sync and AI chat
  SSE endpoints. Verify the main location keeps `proxy_buffering off` (documented for nginx) and add
  a note that Admin CLI streaming relies on it plus the SSE heartbeat; no `/hubs/` or WebSocket
  config changes are required. For nginx, optionally raise `proxy_read_timeout` on the stream path.

## 11. Implementation phases

1. **CLI prerequisites** — `DOTNETCLOUD_NO_SUDO` skip, redirected-stdin password fallback, color
   forcing under redirection, exit-flush check, tests.
2. **Server core** — options, catalog, policy, ANSI tokenizer, process runner, session manager,
   history/audit, confirmation service, `AdminCliController` (REST + SSE), DI/config wiring, tests.
3. **UI** — DTOs + API client + SSE JS pump, `/admin/cli` page (`razor`/`razor.cs`/`razor.css`),
   nav entry, confirm dialog, terminal styling, disabled/unavailable states.
4. **Verification & docs** — build, tests, live deploy verification, tracking docs updated.

## 12. Decisions (recorded 2026-12-24)

Resolved with the user during review:

1. **Default feature flag:** **on by default** (`AdminCli:Enabled = true`); can be disabled in config.
2. **Default enabled command set:** **full planned allowlist except root/dev commands** — read-only +
   module lifecycle/install/rollback/uninstall + component restart + data-store + files
   default-content + backup/restore/migrate; excludes `setup`, service `start/stop/restart`, `update`,
   `cert-renew`, and `module dev/pack/feed/keygen`. Destructive commands require the confirmation
   token.
3. **Root/systemd commands** remain excluded in web v1 (covered by decision 2).
4. **Terminal fidelity:** **basic ANSI color rendering** via a small server-side SGR tokenizer +
   CSS classes (no npm dependency, no raw HTML).
5. **Long-running behaviour:** **keep running and reattach** — process survives browser disconnect,
   unlimited default runtime, output mirrored to a rotating server log; page reattaches and replays
   missed output.
6. **History persistence:** **persist per-admin history in the DB** (new table + migration), plus the
   audit log.
7. **Empty Enter / help:** pressing Enter with no command lists all available commands; `help`,
   `help <command>`, `<command> --help` and `-h` explain each catalog command (description, usage,
   options, risk, examples) without spawning the CLI.

## 13. Review corrections (2026-12-24)

Self-review against the codebase found and fixed these issues in this plan:

1. **UI transport was wrong for this app.** `InteractiveAuto` pages in `DotNetCloud.UI.Web.Client`
   have no SignalR client (`Microsoft.AspNetCore.SignalR.Client` is not referenced; no SignalR JS
   bundle in the web UI) and Blazor WASM `HttpClient` cannot stream a response body. Existing
   realtime notification flow is a server-circuit loopback connection, not a browser hub client.
   Fixed by choosing **REST + SSE** and a small vanilla-JS fetch pump (same as `ModuleStreamClient`),
   which works in both InteractiveAuto modes with cookie auth and adds no dependency/hub surface.
2. **CLI child environment gaps.** Forwarding only a generic allowlist would drop
   `DOTNETCLOUD_CONFIG_DIR`/`DATA_DIR`/`LOG_DIR`/`MODULES_DIR`/`INSTALL_DIR`, `PATH`, `HOME`,
   temp vars → CLI resolves different install/data dirs. Documented in §4.2.1 and §7.
3. **Systemd sandbox.** The unit applies `ProtectSystem=strict` + `ReadWritePaths` as the
   `dotnetcloud` service user; every allowlisted command must be verified as that user within those
   writable paths (backups under `DATA_DIR` are inside; service/root commands stay excluded).
4. **Missing-binary availability.** `Enabled=true` is the default, but dev checkouts, Docker/Helm
   images may have no CLI binary; `GET availability` and startup validation now report
   `available:false` instead of failing.
5. **Singleton/scoped DI trap.** `AdminCliSessionManager` is a singleton; audit/history writes must
   create a scope via `IServiceScopeFactory` (mirrors the `PresenceService` note).
6. **Color under redirection.** `Console.ForegroundColor` may be suppressed when stdout is a pipe;
   added a CLI prerequisite to verify and force SGR emission. Also noted only `PromptPassword` uses
   `Console.ReadKey` (verified by grep — no other TTY-only console APIs in the CLI).
7. **Command syntax in the allowlist table** aligned with the real CLI (module install/verify args,
   `backup restore`, `restore <file>`, `backup manifest`, `logs --follow` confirmed to exist).
8. **Resolved leftovers:** removed stale open-question references from the allowlist; audit action
   decision fixed (append `AdminCliCommand`); password-prompt masking and no-stdin-in-history rule
   added.

## 14. Second review pass (2026-12-24)

Checked the corrected plan against repo conventions; fixed these remaining gaps:

1. **Account deletion / GDPR.** History rows store admin command lines and would outlive a deleted
   admin. Added FK cascade + `UserDeletedEvent` cleanup and killed running sessions for deleted users;
   unfinished history rows are reconciled at startup (server crash/systemd stop).
2. **Finished-session retention was implicit.** A process that finishes while the browser is away
   must still replay its output + exit code on return. Manager now keeps finished sessions until
   dismissed/next start/TTL; one active SSE reader per session (new stream supersedes).
3. **Graceful cancel.** `Process.Kill(entireProcessTree:true)` is SIGKILL; changed cancel to
   SIGTERM/`CloseMainWindow` → grace period → tree kill so restore/backup can clean up temp files.
4. **Encoding on Windows.** CLI prints box-drawing/`✓` glyphs; set UTF-8 when redirected and decode
   stdout/stderr as UTF-8 in the process runner.
5. **UI wiring details.** Register the new JS-backed stream client in both the Core.Server (server
   interactive) and UI.Web.Client (WASM) DI containers; include the JS module via `App.razor` with
   the existing version-query convention; CSP `connect-src 'self'` already allows same-origin SSE.
6. **Path argument coverage.** Extended the `AllowedPathRoots` rule to every path-valued option
   (`--file`, `--key`, `--key-file`, `--signature`, `--storage-root`, `--output`, export/import).
7. **API conventions.** Responses use the repo's `{ success, data }` envelope (SSE aside), all
   mutations are POST (no GET side effects), and output log files are 0600 with bounded rotation.
