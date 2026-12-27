<p align="center">
  <img src="assets/logo.png" alt="Dot — the DotNetCloud mascot" width="128" />
</p>

<h1 align="center">DotNetCloud</h1>

<p align="center"><em>Meet <strong>Dot</strong> — a smiling cloud with a net wrapped around her, and the mascot who completes the name <strong>Dot</strong>NetCloud.</em></p>

<p align="center"><strong>A self-hosted, open-source cloud platform built on .NET 10/C#.</strong></p>

DotNetCloud is a modern alternative to NextCloud and OwnCloud, designed to leverage .NET's async, multithreaded capabilities to provide a comprehensive, extensible cloud solution that anyone can install on their own server.

🌐 **Website:** [www.dotnetcloud.net](https://www.dotnetcloud.net) · **Module store:** [modules.dotnetcloud.net](https://modules.dotnetcloud.net)

---

## What Is DotNetCloud?

DotNetCloud gives you full control of your data by running your own cloud server. Install it on your own hardware, your own domain, and never depend on a third-party cloud provider again.

### Features

| Feature                 | Description                                                                                                                            | Status     | Docs                                              |
| ----------------------- | -------------------------------------------------------------------------------------------------------------------------------------- | ---------- | ------------------------------------------------- |
| 📁 **Files**            | File sync and sharing with desktop client, browser UI with context menus, drag-drop move, upload queue management, and paste-to-upload | ✅ Phase 1 | [Getting Started](docs/user/GETTING_STARTED.md)   |
| 📝 **Document Editing** | Browser-based editing via Collabora Online (LibreOffice-based)                                                                         | ✅ Phase 1 | [Document Editing](docs/user/DOCUMENT_EDITING.md) |
| 💬 **Chat**             | Real-time messaging, channels, direct messages                                                                                         | ✅ Phase 2 | [Chat](docs/user/CHAT.md)                         |
| 📱 **Android App**      | Mobile client with photo auto-upload                                                                                                   | ✅ Phase 2 | [Android App](docs/user/ANDROID.md)               |
| 👤 **Contacts**         | Contact management with CardDAV support                                                                                                | ✅ Phase 3 | [Contacts](docs/user/CONTACTS.md)                 |
| 📅 **Calendar**         | Events, scheduling, CalDAV support                                                                                                     | ✅ Phase 3 | [Calendar](docs/user/CALENDAR.md)                 |
| 📝 **Notes**            | Markdown-based note taking                                                                                                             | ✅ Phase 3 | [Notes](docs/user/NOTES.md)                       |
| 📋 **Tracks**           | Kanban boards and project management                                                                                                   | ✅ Phase 4 | [Tracks](docs/user/TRACKS.md)                     |
| 🖼️ **Photos**           | Photo library, albums, geo-clustering, slideshow, editing                                                                              | ✅ Phase 5 | [Photos](docs/user/PHOTOS.md)                     |
| 🎵 **Music**            | Music player with equalizer, playlists, favorites, Subsonic API                                                                        | ✅ Phase 5 | [Music](docs/user/MUSIC.md)                       |
| 🎬 **Video**            | Video library, collections, subtitles, watch progress, streaming                                                                       | ✅ Phase 5 | [Video](docs/user/VIDEO.md)                       |
| 📧 **Email**            | Integrated email client (SMTP/IMAP/Gmail)                                                                                              | ✅ Phase 6 | [Email](docs/user/EMAIL.md)                       |
| 🔖 **Bookmarks**        | Browser bookmark sync via extension                                                                                                    | ✅ Phase 6 | [Bookmarks](docs/user/BOOKMARKS.md)               |
| 📹 **Video Calls**      | WebRTC video calling and screen sharing                                                                                                | ✅ Phase 7 | [Video Calls](docs/user/VIDEO_CALLS.md)           |
| 🔍 **Search**           | Full-text search across all modules                                                                                                    | ✅ Phase 8 | [Search](docs/user/SEARCH.md)                     |
| 🤖 **AI Assistant**     | LLM-powered assistant via Ollama (local) or Claude/OpenAI (cloud)                                                                      | ✅ Phase 9 | [AI Assistant](docs/user/AI_ASSISTANT.md)         |
| ℹ️ **About**            | Server info, licenses, credits, module manifest viewer                                                                                 | ✅ Phase 9 | —                                                 |
| 🔒 **E2EE**             | Optional zero-knowledge encryption                                                                                                     | 🔜 Future (Phase 10) | —                                                 |

### Roadmap

See [MASTER_PROJECT_PLAN.md](docs/MASTER_PROJECT_PLAN.md) for the full phased implementation plan with detailed status tracking.

| Phase        | Milestone                                                                                                                                               | Status      |
| ------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------- |
| **Phase 0**  | Foundation — core platform, auth, module system, CLI, web shell, observability                                                                          | ✅ Complete |
| **Phase 1**  | Files + Desktop Sync Client — file browser, upload/download, sharing, Collabora editing, bulk operations, trash, tags, versioning, Windows & Linux sync | ✅ Complete |
| **Phase 2**  | Chat + Notifications + Android — real-time messaging, push notifications, Android MAUI client                                                           | ✅ Complete |
| **Phase 3**  | Contacts + Calendar + Notes + NextCloud Migration                                                                                                       | ✅ Complete |
| **Phase 4**  | Project Management (Tracks)                                                                                                                             | ✅ Complete |
| **Phase 5**  | Photos + Music + Video                                                                                                                                  | ✅ Complete |
| **Phase 6**  | Email + Bookmarks                                                                                                                                       | ✅ Complete |
| **Phase 7**  | Video Calling + Screen Sharing                                                                                                                          | ✅ Complete |
| **Phase 8**  | Search                                                                                                                                                  | ✅ Complete |
| **Phase 9**  | AI Assistant                                                                                                                                            | ✅ Complete |
| **Phase 10** | End-to-End Encryption (E2EE)                                                                                                                            | 🔜 Future   |
| **Phase 11** | Auto-Updates — server, CLI, admin UI, desktop, Android                                                                                                  | ✅ Complete |

---

## Why DotNetCloud?

- **Own your data** — Self-hosted on your server, your domain, your rules
- **Modern platform** — Built on .NET 10 with true async/multithreaded performance, overcoming the limitations PHP-based alternatives have hit
- **Extensible** — Third-party developers can build modules with the same power as first-party features using a well-documented plugin API
- **Cross-platform** — Server runs on Windows and Linux. Clients for Windows, Linux, and Android.
- **Multiple databases** — Supports PostgreSQL and SQL Server via Entity Framework Core
- **Secure** — Process-isolated modules, granular permissions, OAuth2/OIDC, MFA (TOTP + FIDO2), optional zero-knowledge encryption
- **Easy to install** — One-command setup with interactive wizard

---

## Quick Start

> **Documentation index:** [docs/README.md](docs/README.md) — every architecture note, admin/API/user guide and implementation plan in one place.

> **Full installation guide:** [docs/admin/server/INSTALLATION.md](docs/admin/server/INSTALLATION.md) — covers Linux, Windows, and Docker with manual and automated install paths, reverse proxy setup, TLS, and troubleshooting.

> **User documentation:** [docs/user/README.md](docs/user/README.md) — guides for every feature, written for end users.

### Linux (Debian/Ubuntu/Mint)

```sh
curl -fsSL https://raw.githubusercontent.com/LLabmik/DotNetCloud/main/tools/install.sh | bash
```

The installer now runs the beginner-friendly setup automatically on a fresh install.
If you need to run it again later, use:

```sh
sudo dotnetcloud setup --beginner
```

During beginner setup, DotNetCloud now asks one simple deployment question:

- private home/LAN or local test install: uses self-signed HTTPS on DotNetCloud directly
- public internet with a real domain name behind a reverse proxy: keeps DotNetCloud on local HTTP and tells you to put nginx, Apache, Caddy, or another reverse proxy with TLS in front of it
- public internet directly on the DotNetCloud server: lets DotNetCloud serve HTTPS itself when you already have a public certificate file, while still explaining why a reverse proxy is usually the better public setup

If you choose the reverse-proxy option and want a beginner-friendly walkthrough, see:

- [docs/admin/server/REVERSE_PROXY_BEGINNER_GUIDE.md](docs/admin/server/REVERSE_PROXY_BEGINNER_GUIDE.md)

### Windows

```powershell
winget install DotNetCloud
dotnetcloud setup --beginner
```

For a one-command IIS reverse-proxy install, see the [Windows + IIS Install Guide](docs/admin/server/WINDOWS_IIS_INSTALL_GUIDE.md).

### Docker

```sh
docker compose up -d
```
The container entrypoint runs first-time setup automatically. Use `docker compose logs -f dotnetcloud` to follow startup.

---

## Architecture

DotNetCloud uses a **modular monolith with process-isolated modules** architecture. Each module (Files, Chat, Calendar, etc.) runs in its own process, communicating with the core via gRPC over Unix sockets or Named Pipes. This provides:

- **Security** — Modules can't access each other's data or the core's sensitive data
- **Reliability** — A crashed module doesn't take down the whole system
- **Extensibility** — Third-party modules use the exact same architecture as first-party ones

```mermaid
graph TB
    %% ── Clients ──────────────────────────────────────────────
    subgraph Clients["Clients"]
        direction LR
        BlazorUI["🌐 Blazor Web UI<br/><small>Interactive Server + WASM</small>"]
        Desktop["🖥️ Desktop Sync Client<br/><small>Avalonia · Windows &amp; Linux</small>"]
        Android["📱 Android App<br/><small>.NET MAUI</small>"]
        BrowserExt["🧩 Browser Extension<br/><small>Bookmark Sync</small>"]
        CLI["⌨️ CLI<br/><small>dotnetcloud setup / serve / …</small>"]
    end

    %% ── Core Process ─────────────────────────────────────────
    subgraph Core["DotNetCloud Core Process (Supervisor)"]
        direction TB

        subgraph CoreServices["Core Services"]
            direction LR
            Supervisor["Process<br/>Supervisor"]
            AuthServer["OpenIddict<br/>OAuth2 / OIDC"]
            Identity["ASP.NET Core<br/>Identity + MFA"]
            SignalR["SignalR Hub<br/><small>Real-time · Presence</small>"]
            PushNotif["Push<br/>Notifications<br/><small>FCM · APNs</small>"]
            CapSystem["Capability<br/>System"]
            EventBus["Event Bus<br/><small>Pub / Sub</small>"]
        end

        subgraph Infra["Shared Infrastructure"]
            direction LR
            Serilog["Serilog<br/><small>Structured Logging</small>"]
            OTel["OpenTelemetry<br/><small>Metrics · Traces</small>"]
            HealthChecks["Health Checks<br/><small>/health · /ready · /live</small>"]
            SecurityMW["Security<br/>Middleware<br/><small>CSP · HSTS · Headers</small>"]
        end

        RESTAPI["REST API  ·  gRPC Host"]
    end

    %% ── Module Processes ─────────────────────────────────────
    subgraph Modules["Module Processes (Process-Isolated)"]
        direction LR

        subgraph FilesM["📁 Files Module"]
            direction TB
            FilesLogic["Files · Sharing<br/>Trash · Versions<br/>Chunked Upload"]
            FilesWOPI["WOPI Host"]
            FilesDB[("Files DB<br/><small>files.*</small>")]
            FilesLogic --- FilesDB
        end

        subgraph ChatM["💬 Chat Module"]
            direction TB
            ChatLogic["Channels · DMs<br/>Reactions · Typing"]
            ChatDB[("Chat DB<br/><small>chat.*</small>")]
            ChatLogic --- ChatDB
        end

        subgraph CalM["📅 Calendar Module"]
            direction TB
            CalLogic["Events · Recurring<br/>CalDAV"]
            CalDB[("Calendar DB<br/><small>calendar.*</small>")]
            CalLogic --- CalDB
        end

        subgraph ConM["👤 Contacts Module"]
            direction TB
            ConLogic["vCard · Groups<br/>CardDAV"]
            ConDB[("Contacts DB<br/><small>contacts.*</small>")]
            ConLogic --- ConDB
        end

        subgraph NotesM["📝 Notes Module"]
            direction TB
            NotesLogic["Markdown · Tags<br/>Folders · Search"]
            NotesDB[("Notes DB<br/><small>notes.*</small>")]
            NotesLogic --- NotesDB
        end

        subgraph TracksM["📋 Tracks Module"]
            direction TB
            TracksLogic["Boards · Cards<br/>Sprints · Time"]
            TracksDB[("Tracks DB<br/><small>tracks.*</small>")]
            TracksLogic --- TracksDB
        end

        subgraph PhotosM["🖼️ Photos Module"]
            direction TB
            PhotosLogic["Library · Albums<br/>Geo · Slideshow"]
            PhotosDB[("Photos DB<br/><small>photos.*</small>")]
            PhotosLogic --- PhotosDB
        end

        subgraph MusicM["🎵 Music Module"]
            direction TB
            MusicLogic["Library · Playlists<br/>Streaming · Subsonic"]
            MusicDB[("Music DB<br/><small>music.*</small>")]
            MusicLogic --- MusicDB
        end

        subgraph VideoM["🎬 Video Module"]
            direction TB
            VideoLogic["Library · Collections<br/>Subtitles · Streaming"]
            VideoDB[("Video DB<br/><small>video.*</small>")]
            VideoLogic --- VideoDB
        end

        subgraph EmailM["📧 Email Module"]
            direction TB
            EmailLogic["SMTP · IMAP<br/>Gmail · Folders"]
            EmailDB[("Email DB<br/><small>email.*</small>")]
            EmailLogic --- EmailDB
        end

        subgraph BookmarksM["🔖 Bookmarks Module"]
            direction TB
            BookmarksLogic["Sync · Tags<br/>Collections"]
            BookmarksDB[("Bookmarks DB<br/><small>bookmarks.*</small>")]
            BookmarksLogic --- BookmarksDB
        end

        subgraph SearchM["🔍 Search (core capability)"]
            direction TB
            SearchLogic["Full-Text Search<br/>Cross-Module Index"]
        end

        subgraph AIM["🤖 AI Module"]
            direction TB
            AILogic["LLM Assistant<br/>Ollama · Claude · OpenAI"]
            AIDB[("AI DB<br/><small>ai.*</small>")]
            AILogic --- AIDB
        end

        subgraph AboutM["ℹ️ About Module"]
            direction TB
            AboutLogic["Server Info<br/>Licenses · Credits"]
        end
    end

    %% ── External / Managed Components ────────────────────────
    subgraph Managed["Managed Components (Optional)"]
        direction LR
        Collabora["📄 Collabora CODE<br/><small>Document Editing · WOPI</small>"]
        LiveKit["📹 LiveKit<br/><small>WebRTC SFU · Video Calls</small>"]
    end

    %% ── Core Database ────────────────────────────────────────
    CoreDB[("Core Database<br/><small>PostgreSQL · SQL Server</small><br/><small>Users · Roles · Teams · Orgs<br/>Permissions · Settings · Modules</small>")]

    %% ── Connections: Clients → Core ──────────────────────────
    BlazorUI -- "HTTP · SignalR<br/>WebSocket" --> RESTAPI
    Desktop -- "REST API<br/>OAuth2 PKCE" --> RESTAPI
    Android -- "REST API · SignalR<br/>OAuth2 PKCE" --> RESTAPI
    BrowserExt -- "REST API<br/>OAuth2 PKCE" --> RESTAPI
    CLI -- "HTTP" --> RESTAPI

    %% ── Connections: Core ↔ Modules (gRPC) ───────────────────
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> FilesLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> ChatLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> CalLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> ConLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> NotesLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> TracksLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> PhotosLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> MusicLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> VideoLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> EmailLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> BookmarksLogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> AILogic
    RESTAPI -- "gRPC<br/><small>Unix Socket / Named Pipe</small>" --> AboutLogic

    %% ── Connections: Core → Database ─────────────────────────
    CoreServices --> CoreDB

    %% ── Connections: Managed Components ──────────────────────
    FilesWOPI <-- "WOPI Protocol" --> Collabora
    SignalR -. "WebRTC Signaling" .-> LiveKit

    %% ── Desktop Sync Detail ──────────────────────────────────
    Desktop -- "REST API<br/>Chunked Upload" --> RESTAPI

    %% ── Styling ──────────────────────────────────────────────
    classDef clientNode fill:#4a90d9,stroke:#2c5f8a,color:#fff
    classDef coreNode fill:#2ecc71,stroke:#1a9c54,color:#fff
    classDef moduleNode fill:#e67e22,stroke:#c0651a,color:#fff
    classDef dbNode fill:#9b59b6,stroke:#7d3c98,color:#fff
    classDef managedNode fill:#95a5a6,stroke:#7f8c8d,color:#fff
    classDef infraNode fill:#1abc9c,stroke:#148f77,color:#fff

    class BlazorUI,Desktop,Android,BrowserExt,CLI clientNode
    class Supervisor,AuthServer,Identity,SignalR,PushNotif,CapSystem,EventBus,RESTAPI,SearchLogic coreNode
    class Serilog,OTel,HealthChecks,SecurityMW infraNode
    class FilesLogic,FilesWOPI,ChatLogic,CalLogic,ConLogic,NotesLogic,TracksLogic,PhotosLogic,MusicLogic,VideoLogic,EmailLogic,BookmarksLogic,AILogic,AboutLogic moduleNode
    class CoreDB,FilesDB,ChatDB,CalDB,ConDB,NotesDB,TracksDB,PhotosDB,MusicDB,VideoDB,EmailDB,BookmarksDB,AIDB dbNode
    class Collabora,LiveKit managedNode
```

For full details, see the [Architecture Document](docs/architecture/ARCHITECTURE.md).

---

## Platform Support

| Platform                   | Server    | Desktop Client | Mobile Client  |
| -------------------------- | --------- | -------------- | -------------- |
| **Windows**                | ✅        | ✅ (Avalonia)  | —              |
| **Linux (Debian-derived)** | ✅        | ✅ (Avalonia)  | —              |
| **Android**                | —         | —              | ✅ (.NET MAUI) |
| **macOS**                  | 🔜 Future | 🔜 Future      | —              |
| **iOS**                    | —         | —              | 🔜 Future      |

### Deployment Options

| Option                                   | Reverse Proxy                         |
| ---------------------------------------- | ------------------------------------- |
| Bare metal (built-in process supervisor) | IIS, Apache, nginx, or direct Kestrel |
| Docker Compose                           | Any                                   |
| Kubernetes (Helm chart)                  | Any                                   |

### Database Support

| Database   | Status       |
| ---------- | ------------ |
| PostgreSQL | ✅ Supported |
| SQL Server | ✅ Supported |

---

## Desktop Sync Client

The sync client keeps your files synchronized between your devices and your DotNetCloud server.

- **Background sync** — The Avalonia tray app hosts the sync engine in-process and keeps syncing while it runs
- **Tray app** — Shows sync status, folder selection, account settings
- **Multi-user** — Multiple OS users on the same machine each get fully isolated sync (independent credentials, sync folders, and selective-sync settings). Single-account per OS user install today; multi-account planned.
- **Chunked, resumable uploads** — Large files sync efficiently; interrupted transfers resume automatically
- **Conflict resolution** — Both versions are kept with a clear notification to resolve
- **Selective sync** — Choose which folders sync to which devices

**Get started:** [Installation & Setup](docs/clients/desktop/SETUP.md) · [User Guide](docs/user/SYNC_CLIENT.md) · [Troubleshooting](docs/clients/desktop/TROUBLESHOOTING.md)

---

## Building Modules

DotNetCloud is designed for extensibility. Third-party developers can build modules that integrate deeply with the platform — adding database tables, API endpoints, Blazor UI pages, background jobs, and event handlers.

A module builds against the SDK of the platform it runs on. There are three supported ways to get it:

- **nuget.org (recommended for out-of-tree modules):** `DotNetCloud.Modules.Sdk` is published to
  nuget.org, so restore is anonymous — no source to add and no credentials. Pin the platform
  version:

  ```sh
  dotnet add package DotNetCloud.Modules.Sdk --version 0.8.0
  ```

- **GitHub Packages (mirror):** the same package is published to
  `https://nuget.pkg.github.com/LLabmik/index.json`. GitHub Packages requires a GitHub token with
  `read:packages` even though the package is public; an anonymous restore returns `401`. Add the
  source once, then pin the platform version:

  ```sh
  dotnet nuget add source https://nuget.pkg.github.com/LLabmik/index.json \
    --name dotnetcloud-github \
    --username <your-github-user> \
    --password <token-with-read:packages> \
    --store-password-in-clear-text
  dotnet add package DotNetCloud.Modules.Sdk --version 0.8.0
  ```

  Use a GitHub `read:packages` token, not a NuGet.org API key. The
  [SDK README](src/SDK/DotNetCloud.Modules.Sdk/README.md) has the `NuGet.config` form and the
  Windows credential note.

- **Installed platform (offline, exact match):** every release also carries the same package in
  `sdk-feed/` beside the server, so a module can be built against precisely the platform it runs on:

  ```sh
  dotnet new install <install>/templates/dotnetcloud-module
  dotnet new dotnetcloud-module -n MyCustomModule --sdkFeed <install>/sdk-feed
  ```

See the [Module Development Guide](docs/guides/MODULE_DEVELOPMENT.md) for the full walkthrough, including the [Example Module](src/Modules/Example/) as a working reference.

The contract is one package, `DotNetCloud.Modules.Sdk` — manifest model, capability tiers, gRPC/REST
clients, host lifecycle, data base and the browser-side SDK together. Its
[README](src/SDK/DotNetCloud.Modules.Sdk/README.md) covers the feed, version pinning and which half
of the package a server or browser project gets. `DotNetCloudSdkVersion` must match the platform
version; **0.7.6 or later** is required for `ITeamDirectory` and the module API file
`DeleteFileAsync`/`CreateFolderAsync` calls (0.7.5 and earlier do not have them). Prefer 0.8.0 or
later when the server can be upgraded: 0.7.6 predates the 10.0.16 dependency security fixes.

The optional modules in `src/Modules/{AI,Bookmarks,Email,Example,Photos,Tracks}` build against the
platform's **contract packages**, exactly as a third-party module does — so they need the local SDK
feed, and they live outside the ordinary `DotNetCloud.CI.slnf` build:

```sh
pwsh ./scripts/pack-module-sdk.ps1                # once per contract change; writes .sdk-feed/
dotnet build DotNetCloud.Modules.slnf
dotnet test DotNetCloud.Modules.slnf
```

`scripts/sync-sdk-feed.ps1` is the bootstrap for a repository that only has the pinned version: it
resolves it from `-From`, `DOTNETCLOUD_SDK_FEED`, an installed platform's `sdk-feed/`, or GitHub
Packages (set `GITHUB_TOKEN` with `read:packages`), and writes it into the local feed.


---

## Migrating from NextCloud

NextCloud migration is **planned but not yet implemented**. The current `dotnetcloud migrate` command only applies EF Core database migrations; there is no `--from nextcloud` importer yet.

---

## Documentation

### Server Administration

- [Installation Guide](docs/admin/server/INSTALLATION.md) — one-line install, manual install, build from source, Docker, non-interactive setup
- [Windows + IIS Install Guide](docs/admin/server/WINDOWS_IIS_INSTALL_GUIDE.md) — beginner-friendly IIS reverse-proxy setup
- [Docker Beginner Guide](docs/admin/server/DOCKER_BEGINNER_GUIDE.md) — deploy DotNetCloud with Docker from scratch
- [Reverse Proxy Beginner Guide](docs/admin/server/REVERSE_PROXY_BEGINNER_GUIDE.md) — Apache-first walkthrough with Caddy alternative
- [Server Configuration](docs/admin/server/CONFIGURATION.md) — Kestrel, TLS, auth, logging, rate limiting, CORS, telemetry
- [Upgrading](docs/admin/server/UPGRADING.md) — update, rollback, version compatibility
- [Backup & Restore](docs/admin/BACKUP.md)
- [Collabora Administration](docs/admin/COLLABORA.md) — browser-based document editing setup
- [Gmail OAuth Setup](docs/admin/GMAIL_OAUTH_SETUP.md) — Gmail integration configuration
- [Files Module Configuration](docs/admin/CONFIGURATION.md) — storage, quotas, trash retention, versioning controls
- [PIM Module Administration](docs/admin/PIM_MODULES.md) — Contacts, Calendar, Notes configuration and operations
- [Video Calling Administration](docs/admin/VIDEO_CALLING.md) — LiveKit setup and configuration
- [AI Assistant Administration](docs/admin/AI_ASSISTANT.md) — LLM provider setup (Ollama, Claude, OpenAI)
- [Phase 3 Release Notes](docs/admin/PHASE_3_RELEASE_NOTES.md) — PIM suite release notes and upgrade instructions

### User Guides

- [Getting Started with Files](docs/user/GETTING_STARTED.md)
- [Document Editing](docs/user/DOCUMENT_EDITING.md) — Collabora Online browser-based document editing
- [Contacts](docs/user/CONTACTS.md) — manage contacts, groups, CardDAV sync, vCard import/export
- [Calendar](docs/user/CALENDAR.md) — calendars, events, reminders, CalDAV sync, iCalendar import/export
- [Notes](docs/user/NOTES.md) — Markdown notes, folders, tags, version history, sharing
- [Video Calls](docs/user/VIDEO_CALLS.md) — WebRTC video calling and screen sharing
- [AI Assistant](docs/user/AI_ASSISTANT.md) — using the LLM-powered assistant
- [Auto Updates](docs/user/AUTO_UPDATES.md) — automatic update configuration

### Clients

- [Desktop Sync Client Setup](docs/clients/desktop/SETUP.md) · [User Guide](docs/user/SYNC_CLIENT.md) · [Troubleshooting](docs/clients/desktop/TROUBLESHOOTING.md)
- [Android App User Guide](docs/user/ANDROID.md) · [Developer README](docs/clients/android/README.md) · [Setup](docs/clients/android/SETUP.md)
- [Browser Extension](docs/clients/BROWSER_EXTENSION_INSTALLATION.md) — bookmark sync extension setup

### Developer

- [Architecture](docs/architecture/ARCHITECTURE.md) — system design and module architecture
- [API Reference](docs/api/README.md) — REST API, authentication, response format
- [Module Development](docs/guides/MODULE_DEVELOPMENT.md) — build your own modules
- [Development Workflow](docs/development/DEVELOPMENT_WORKFLOW.md)
- [Database Setup](docs/development/DATABASE_SETUP.md)
- [IDE Setup](docs/development/IDE_SETUP.md)
- [Docker Setup](docs/development/DOCKER_SETUP.md)
- [Running Tests](docs/development/RUNNING_TESTS.md)

---

## Technology Stack

| Component                   | Technology                                       |
| --------------------------- | ------------------------------------------------ |
| Server                      | ASP.NET Core (.NET 10)                           |
| Web UI                      | Blazor                                           |
| Desktop Client              | Avalonia                                         |
| Mobile Client               | .NET MAUI (Android)                              |
| Database ORM                | Entity Framework Core                            |
| Auth                        | ASP.NET Core Identity + OpenIddict (OAuth2/OIDC) |
| Real-time                   | SignalR                                          |
| Module IPC                  | gRPC                                             |
| Video (optional)            | LiveKit (Apache 2.0)                             |
| Document Editing (optional) | Collabora CODE / Collabora Online (MPL-2.0)      |
| Logging                     | Serilog                                          |
| Telemetry                   | OpenTelemetry                                    |

All dependencies are open source with permissive licenses. Zero cost. See the [full dependency list](docs/architecture/ARCHITECTURE.md#21-dependencies).

---

## Contributing

DotNetCloud is open source and welcomes contributions!

### Developer Quick Setup

For detailed, consistent commit messages (including AI-assisted workflows), set the repository commit template once in your clone:

```sh
git config commit.template .gitmessage
```

See `CONTRIBUTING.md` for full commit guidance and examples.

- **Repository:** [github.com/LLabmik/DotNetCloud](https://github.com/LLabmik/DotNetCloud) (primary)
- **License:** AGPL-3.0 (server & modules), Apache 2.0 (SDK/interfaces)
- **Module SDK:** Apache 2.0 — build proprietary or open-source modules

---

## License

- **Server & first-party modules:** [AGPL-3.0](LICENSE)
- **DotNetCloud.Core SDK (interfaces):** [Apache-2.0](src/Core/DotNetCloud.Core/LICENSE)
- **Documentation:** [CC BY-SA 4.0](docs/LICENSE)
- **Logo & mascot (Dot):** [CC BY-ND 4.0](assets/LICENSE) — © 2026 Ben P Kimball dba LLabmik Software Development

---

## Support

DotNetCloud is free and open source. Commercial support and services are available for individuals and organizations.

📧 Contact: [dotnetcloud.net](https://dotnetcloud.net)
