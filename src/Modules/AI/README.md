# DotNetCloud AI Assistant Module

Streaming LLM chat with conversation history, running as a process-isolated, sandboxed module with
its own web UI and Home-page widget.

## Overview

- **Own data store.** `dataStore: "isolated"` — the module self-migrates into the schema and
  principal the core provisions for it. `AiDbContext` and both provider migration sets are
  schema-neutral: the scoped connection string's `search_path` (PostgreSQL) or default schema
  (SQL Server) decides where `Conversations`, `ConversationMessages` and `__EFMigrationsHistory`
  land. Never name a schema in a sandboxed module's model or migrations.
- **Own UI.** The module serves its Blazor WebAssembly app from `wwwroot/` (`index.html` plus
  `_framework`) and the Home-page widget from `wwwroot/widget/`; the core frames both at
  `/apps/dotnetcloud.ai/`. Every asset path is relative and every API call is same-origin to the
  frame. Model output is rendered by a small markdown renderer that only ever creates text nodes and a
  fixed element set, so a model cannot inject markup into the core's origin.
- **Identity.** There is no cookie scheme. The core proxy strips the browser's session and injects a
  `dnc-user-assertion`; the module answers 401 (never 500) when it is missing, and the acting user is
  always the asserted subject — never a user id from the request payload.
- **Administrator-configured provider.** The provider, base URL, model, token limits and API key live
  in the core's **module settings plane** (`dotnetcloud.ai` namespace), written by an administrator
  from the module's admin page and read through `GetSetting` on the module API. Secret values are
  encrypted at rest by the core and are never returned to a browser.
- **Context management.** Prompts are budgeted in tokens; when the next prompt would cross the
  high-water mark, old exchanges are compacted into a rolling summary and a code-assembled
  session-state block, with a durable watermark. Compaction runs on the queue's background lane
  after a turn and falls back to a hard drop if the provider reports a context-length error. The
  chat header shows server-computed usage with a high-water tick and **Compact now**, and SSE
  `context` frames keep it current before and after each answer.
- **No capability over-request.** The module declares `IAuditLogger`, `IModuleSettings`, `IFileDirectory`
  and `IFileWriter` plus the `files:read` and `files:write` consent scopes. Conversations never leave
  the module's schema, and the module publishes no cross-module events; file tools are audited and
  consent-gated, and writes additionally need an explicit user confirmation.
- **Tool calling.** A server-side agent loop executes capped tools through `OllamaClient` `tools`.
  Read tools: `files.search`, `files.list`, `files.get_meta`, `files.read`, `files.read_many`,
  `files.read_document` (PDF/DOCX/PPTX/ODT/RTF/HTML extraction), `files.sheet` (XLSX/XLS/ODS sheet
  names and bounded ranges) and `files.search_content` (full-text content search), with
  untrusted-document wrapping, bounded excerpts and a 6-read content budget per message. Write
  tools: `files.create`, `files.append`, `files.update` — two-phase, tool-call-bound confirmation
  before anything is written (3 writes per message).
- **Admin mode.** Administrators can switch a conversation to admin mode; it advertises grouped
  administration tools — `admin.module`, `admin.logs`, `admin.system`, `admin.maintenance` — plus
  the `admin.cli.help` discovery tool (generated from the shared operation catalogue), behind the
  privileged `IAdminOperations` capability. Read-only operations run directly; mutating ones are
  proposed and execute only after the user presses **Confirm** in the chat UI
  (`admin_confirmation` SSE frame, 15-minute expiry, tool-call bound). Destructive operations
  (`module.uninstall`, `datastore.destroy`, `backup.restore`) are not offered. Budget: three
  operations per message, 30 s timeout, one audit row per call.
- **Erasure.** `AiUserErasureHandler` deletes the deleted user's conversations and messages,
  including conversations the user had soft-deleted.

## Manifest

| Field | Value |
| ----- | ----- |
| `id` | `dotnetcloud.ai` |
| `dataStore` | `isolated` |
| `capabilities` | `IAuditLogger`, `IModuleSettings`, `IFileDirectory`, `IFileWriter` |
| `userConsentScopes` | `files:read`, `files:write` — required before file tools can read or write a user's files |
| admin capability | `IAdminOperations` (privileged) — **not declared**; an administrator grants it in the Capabilities panel to enable admin mode, and every call re-checks the Administrator role |
| `ui` | iframe app with a sidebar entry and a Home-page widget |

## Settings

| Key | Meaning | Secret |
| --- | ------- | ------ |
| `Provider` | `ollama`, `openai` or `anthropic` | no |
| `ApiBaseUrl` | Base URL of the LLM API | no |
| `ApiKey` | API key for a cloud provider (not needed for Ollama) | **yes** |
| `OrganizationId` | Optional organization id (OpenAI) | no |
| `DefaultModel` | Model new conversations use | no |
| `MaxTokens` | Maximum tokens per response (`0` = provider default) | no |
| `RequestTimeoutSeconds` | LLM request timeout | no |
| `ContextWindowTokens` | Context window in tokens (default 65536; must match the Ollama window) | no |
| `OutputReserveTokens` | Tokens reserved for the model's reply (default 4096) | no |
| `SafetyMarginTokens` | Estimator-error allowance (default 2048) | no |
| `HighWaterTokens` | Prompt size at which compaction becomes due (default 45000) | no |
| `LowWaterTokens` | Target prompt size after compaction (default 30000) | no |
| `MinGrowthSinceCompaction` | Minimum growth before another compaction is due (default 4000) | no |
| `ToolResultMaxTokens` | Maximum tokens returned by a single tool call (default 1500) | no |
| `FileExcerptMaxChars` | Default file excerpt read size (default 8000) | no |

Every key falls back to this host's `appsettings.json` (`AI:*`) so a standalone development host
still runs.

## Project structure

```
src/Modules/AI/
├── manifest.json                          # The manifest that ships (single source of truth)
├── DotNetCloud.Modules.AI/                # Domain contracts, events, module lifecycle
├── DotNetCloud.Modules.AI.Data/           # EF Core context, migrations (PostgreSQL), services
├── DotNetCloud.Modules.AI.Data.SqlServer/ # Migrations (SQL Server)
└── DotNetCloud.Modules.AI.Host/           # The sandboxed host: gRPC + REST + its own wwwroot
```

## Building and packaging

```bash
# Build (needs the platform SDK feed — see the repository README)
dotnet build src/Modules/AI/DotNetCloud.Modules.AI.Host/DotNetCloud.Modules.AI.Host.csproj -c Release

# Package (signed with the publisher key). The packer lives in tools/ in this repository and
# validates with the platform's own manifest loader and package format.
./scripts/pack-module.ps1 -Module AI -SignKey ~/.keys/dotnetcloud-official-2026.key.json
# -> packages/dotnetcloud.ai/<version>/dotnetcloud.ai-<version>.dncpkg (+ .sig)
```

The package must contain `manifest.json`, `LICENSE`, `README.md` and `CHANGELOG.md` beside it; the
packer copies whatever documents sit next to the manifest.

## License

AGPL-3.0-or-later — see [LICENSE](LICENSE).
