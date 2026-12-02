# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

DotNetCloud is a self-hosted, open-source cloud platform (.NET 10 / C#) — a modern alternative to NextCloud. It uses a **modular monolith with process-isolated modules** communicating via gRPC over Unix sockets or Named Pipes. Phases 0–9 and 11 are complete (core platform, Files + desktop sync, Chat + Android, Contacts/Calendar/Notes, Tracks, Photos/Music/Video, Email/Bookmarks, video calls, search, AI assistant, auto-updates); Phase 10 (end-to-end encryption) is still future work.

## Commands

```bash
# Build
dotnet restore
dotnet build
dotnet build -c Release

# Test
dotnet test
dotnet test tests/DotNetCloud.Core.Tests/
dotnet test tests/DotNetCloud.Core.Data.Tests/
dotnet test --collect:"XPlat Code Coverage"
dotnet watch test

# Format & lint (code style is enforced at build time via Directory.Build.props)
dotnet format
dotnet build /p:EnforceCodeStyleInBuild=true
```

### Database Migrations

The `--project` flag targets `DotNetCloud.Core.Data`; output dir differentiates providers.

```bash
# PostgreSQL (default)
dotnet ef migrations add <MigrationName> \
  --project src/Core/DotNetCloud.Core.Data \
  --context CoreDbContext

# SQL Server
dotnet ef migrations add <MigrationName>_SqlServer \
  --project src/Core/DotNetCloud.Core.Data \
  --context CoreDbContext \
  --output-dir Migrations/SqlServer

# Apply
dotnet ef database update --context CoreDbContext
```

## Architecture

### Module System

Each feature (Files, Chat, Calendar, etc.) is a separate process. The core acts as a supervisor. Modules communicate with the core exclusively via gRPC; they cannot access each other's data directly. Third-party modules use the exact same interface as first-party ones.

```
dotnetcloud (core process — supervisor)
├── dotnetcloud-module files      (gRPC)
├── dotnetcloud-module chat       (gRPC)
└── ...
```

### Project Layout

```
src/
  Core/
    DotNetCloud.Core/               # Interfaces & DTOs only (SDK — Apache 2.0)
    DotNetCloud.Core.Auth/          # Identity, OpenIddict, MFA
    DotNetCloud.Core.Data/          # EF Core models, DbContext, migrations
    DotNetCloud.Core.Data.SqlServer/# SQL Server migration assembly
    DotNetCloud.Core.Grpc/          # gRPC contracts and clients
    DotNetCloud.Core.Packaging/     # .dncpkg packaging and signing
    DotNetCloud.Core.Search/        # Full-text search capability (+ extraction worker)
    DotNetCloud.Core.Server/        # Supervisor, REST API, hubs, hosted services
    DotNetCloud.Core.ServiceDefaults/  # Serilog, OpenTelemetry, health checks, security middleware
  Modules/                          # Process-isolated modules: About, AI, Bookmarks, Calendar,
                                    # Chat, Contacts, Email, Example, Files, Music, Notes,
                                    # Photos, Tracks, Video
  Clients/                          # Android (MAUI), BrowserExtension, Core, SyncTray, Updater
  UI/                               # Blazor web UI (Web, Web.Client, Shared, Android)
tests/
  DotNetCloud.Core.Tests/
  DotNetCloud.Core.Data.Tests/
  ...                               # per-module, client, UI and integration test projects
docs/
  architecture/ARCHITECTURE.md      # Full system design
  MASTER_PROJECT_PLAN.md            # Phase-by-phase plan with status
  IMPLEMENTATION_CHECKLIST.md       # Task checklist across all phases
```

### gRPC Communication (MANDATORY)

All current and future modules **MUST** run as process-isolated processes communicating exclusively via gRPC. Direct in-process calls between modules, shared DI container references, and direct cross-module database access are **FORBIDDEN**. This is enforced in code review.

### Core Capability Boundary (MANDATORY)

A concern is a **core capability**, not a module, when it has no user-owned domain of its own and exists only to read/aggregate other modules' data (search, notifications, audit, auth). Core capabilities live in `DotNetCloud.Core.*` libraries and are owned by the core process.

### Core Abstractions (`DotNetCloud.Core`)

- **Capability system** — Hierarchical tier model: Public → Restricted → Privileged → Forbidden. All module access is mediated through typed capability interfaces (`ICapabilityInterface`).
- **Module lifecycle** — `IModule`: `InitializeAsync` → `StartAsync` → `StopAsync`. `IModuleManifest` declares capabilities and events a module needs/produces.
- **Event bus** — Loosely coupled pub/sub (`IEvent`, `IEventHandler<T>`, `IEventBus`) for inter-module communication without direct references.
- **Caller context** — Every operation is tagged with a `CallerContext` (User / System / Module) for auditability and authorization.

### Data Layer (`DotNetCloud.Core.Data`)

- `CoreDbContext` is the single EF Core DbContext. Entity configurations live in `Configuration/`.
- **Multi-database**: PostgreSQL (default) and SQL Server. Naming differs by provider: PostgreSQL uses snake_case schemas (`core.users`), SQL Server uses PascalCase schemas (`[core].[Users]`), controlled by `ITableNamingStrategy`.
- Built-in: soft delete (query filters), automatic timestamp interceptors, ASP.NET Core Identity extension, OpenIddict OAuth2/OIDC entities.

### Shared Infrastructure (`DotNetCloud.Core.ServiceDefaults`)

Configures Serilog (structured JSON logging with sensitive-data masking), OpenTelemetry (OTLP export for Prometheus/Jaeger), health check endpoints (`/health`, `/health/ready`, `/health/live`), and security headers middleware (CSP, HSTS, X-Frame-Options, etc.).

## Documentation Update Requirement

**After completing any implementation task, you MUST update both tracking files using targeted edits (not full-file replacement):**

1. **`/docs/IMPLEMENTATION_CHECKLIST.md`** — Mark completed items `✓`, pending items `☐`.
2. **`/docs/MASTER_PROJECT_PLAN.md`** — Update the Quick Status Summary table AND the step's Status, Deliverables (`✓`/`☐`), and Notes.

Always use **targeted edits** (minimal context around changed lines) to preserve Git history. Full file replacement is a last resort only.

**Checkbox format:** Use `✓` (completed) and `☐` (pending). Never use `[x]` / `[ ]`.

## UI — Material Icons (MANDATORY)

**All Blazor UI icons MUST use the `MaterialIcon` component.** Never use raw emoji, raw spans with icon text, or inline SVGs from other icon sets.

```razor
<!-- ✅ CORRECT -->
<MaterialIcon Icon="home" />
<MaterialIcon Icon="settings" Size="MaterialIconSize.Lg" />
<MaterialIcon Icon="close" CssClass="my-class" />

<!-- ❌ WRONG — raw emoji/text spans/mixed icon systems -->
<span>🏠</span>
<span class="nav-icon">home</span>
<svg viewBox="0 0 24 24">...</svg>
```

**Component location:** `src/UI/DotNetCloud.UI.Shared/Components/DataDisplay/MaterialIcon.razor`

**Icon names:** Use Google Material Icons ligature names (e.g., "home", "dashboard", "folder", "settings", "search"). See https://fonts.google.com/icons for full list.

**SVG path mapping:** If an icon name doesn't render, add its SVG path to `MaterialSvgIcons.cs`. The component renders inline SVGs — no font dependency.

**Size variants:** `MaterialIconSize.Sm` (16px), `.Md` (24px default), `.Lg` (32px), `.Xl` (48px).

**Module-to-icon mapping:** Use `ModuleIconProvider.GetIcon(moduleId)` for search/nav module icons. Use `FileTypeIconProvider.GetIcon(mimeType)` for file type icons.

## Blazor Code & Style Separation (MANDATORY)

A `.razor` file contains **markup and Razor directives only**. All C# logic belongs in a `.razor.cs` code-behind file and all component CSS belongs in a `.razor.css` scoped stylesheet — code and styles must **never** live in the `.razor` file.

**Forbidden:**

- ❌ `@code { ... }` blocks in `.razor`
- ❌ `<style> ... </style>` blocks in `.razor`
- ❌ Static inline `style="..."` with **more than one declaration** (move it to a class in `.razor.css`)
- ✅ A **single** declaration in `style` is fine (`style="font-weight: bold"`, `style="display:none"`) — no class needed

**Required:**

- ✅ C# → `Component.razor.cs` as `public partial class Component` (add `: ComponentBase` when no `@inherits`), namespace matching the `.razor` file
- ✅ CSS → `Component.razor.css` (Blazor CSS isolation)
- ✅ Directives (`@page`, `@using`, `@inject`, `@inherits`, `@implements`, `@attribute`, `@layout`, `@typeparam`, `@rendermode`) stay in `.razor`
- ✅ Runtime-dependent inline styles are allowed, but prefer CSS custom properties (`style="--pct: @pct"`)
- ✅ `<style>` emitted as *content* (e.g. inside an email/HTML preview `MarkupString`) is exempt

Enforcement plan and violation inventory: `docs/BLAZOR_CODE_STANDARDS_PLAN.md`.

## Code Conventions

- **File-scoped namespaces**, nullable reference types enabled, `TreatWarningsAsErrors` — all enforced via `Directory.Build.props`.
- XML doc comments required on all public members.
- Test method naming: `MethodName_Condition_ExpectedResult` (Arrange-Act-Assert).
- Interfaces prefixed with `I`; event types suffixed with `Event`; capability interfaces named `I<CapabilityName>`.
- Current version: `0.7.5` (see `Directory.Build.props`).

## Development Environment

This project is developed on **Windows 11**. When running shell commands in scripts or docs, prefer PowerShell syntax (`Get-Content`, `Get-ChildItem`, backslash paths). The Claude Code shell itself is bash and uses forward-slash paths.

## ⚠️ read_file Tool — Editor Buffer Cache (KNOWN ISSUE)

**Problem:** The `read_file` tool reads from the VS Code **editor document buffer**, NOT from disk. If a file is open in the editor and is modified externally (e.g., by `python3`, `sed`, or git operations writing directly to the file), `read_file` will return **stale/cached content** from the editor buffer.

**Symptoms:**

- `read_file` shows old content that doesn't match `git show HEAD:path` or `cat path`
- `git show` and `sed`/`cat` show the correct latest content
- The file is open in the VS Code editor

**Fix (before using read_file on potentially-stale files):**

```
# Option 1: Close the editor tab (preferred)
workbench.action.closeActiveEditor

# Option 2: Revert the file to reload from disk
workbench.action.files.revert
```

**Reliable fallback when read_file seems wrong:**

```bash
# Use git to read the committed version
git show HEAD:path/to/file

# Use cat/sed to read from disk directly
cat path/to/file
sed -n '10,30p' path/to/file
```

**Prevention:** Always close the editor tab after externally modifying a file, or use `run_in_terminal` with `cat`/`sed`/`git show` as the primary read method for files that may have been modified externally.
