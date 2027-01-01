# AI Assistant Module — Admin Configuration Guide

> **Last Updated:** 2026-12-25  
> **Module ID:** `dotnetcloud.ai`

---

## Overview

The AI Assistant module provides LLM-powered chat, summarization, and content generation for all DotNetCloud users. It supports **local inference** via Ollama (no data leaves your server) and optional **cloud providers** (OpenAI, Anthropic) for organizations that prefer managed APIs.

The module runs as a separate, process-isolated host launched by the core supervisor and communicates
over a per-module socket with a per-launch credential. Users are identified by a short-lived
core-signed assertion — the module holds no cookie scheme and no core database credential.

---

## Module Registration

The AI module is discovered automatically via its `manifest.json` (v2). No manual registration is required.

### Required Core Capabilities

| Capability | Tier | Purpose |
|---|---|---|
| `IAuditLogger` | Restricted | Log AI operations for compliance and debugging |
| `IModuleSettings` | Restricted | Read and write module-scoped settings |
| `IFileDirectory` | Restricted | Read the acting user's files and files shared with them; each call also needs that user's `files:read` consent |
| `IAdminOperations` | Privileged | Run allowlisted server administration operations for an acting administrator |

The module declares the four capabilities listed above. Conversations live in the module's own isolated
schema, provider settings come from the module settings plane, and the module raises no cross-module
events. If a required capability cannot be granted, the module will not start — check the module's
capability grant on the admin page.

`IAdminOperations` is **Privileged**, so a store-installed module is never granted it automatically:
grant it explicitly in the module's **Capabilities** panel if you want the assistant's admin mode to
work. The grant is necessary but not sufficient — every call also re-checks that the acting user holds
the **Administrator** role, and there is no per-user consent scope for administration. The
`files:read` scope is a per-user consent the user grants themselves.

---

## LLM Provider Configuration

### Supported Providers

| Provider | Type | API Key Required | Use Case |
|---|---|---|---|
| **Ollama** | Local / LAN | No | Privacy-first; no data leaves your network |
| **OpenAI** | Cloud | Yes (`sk-...`) | GPT-4o, GPT-4o-mini, o3-mini |
| **Anthropic** | Cloud | Yes | Claude Sonnet, Haiku, Opus |

### Configuration via `appsettings.json`

Settings are located in the AI module's host configuration file:  
`src/Modules/AI/DotNetCloud.Modules.AI.Host/appsettings.json`

#### Ollama (Default — Recommended)

```json
{
  "AI": {
    "Provider": "ollama",
    "Ollama": {
      "BaseUrl": "http://localhost:11434",
      "DefaultModel": "llama3:8b"
    }
  }
}
```

#### OpenAI

```json
{
  "AI": {
    "Provider": "openai",
    "ApiBaseUrl": "https://api.openai.com/",
    "ApiKey": "sk-your-api-key-here",
    "OrganizationId": "org-optional",
    "DefaultModel": "gpt-4o",
    "MaxTokens": 4096,
    "RequestTimeoutSeconds": 300
  }
}
```

#### Anthropic

```json
{
  "AI": {
    "Provider": "anthropic",
    "ApiBaseUrl": "https://api.anthropic.com/",
    "ApiKey": "sk-ant-your-api-key-here",
    "DefaultModel": "claude-sonnet-4-20250514",
    "MaxTokens": 4096,
    "RequestTimeoutSeconds": 300
  }
}
```

### Configuration Reference

| Setting | Default | Description |
|---|---|---|
| `AI:Provider` | `ollama` | LLM backend: `ollama`, `openai`, or `anthropic` |
| `AI:Ollama:BaseUrl` | `http://localhost:11434/` | URL of the Ollama instance (local or LAN) |
| `AI:ApiBaseUrl` | (per provider) | API endpoint for cloud providers. Change for compatible proxies. |
| `AI:ApiKey` | (empty) | API key for OpenAI or Anthropic. Not required for Ollama. Stored encrypted in the database when set via the admin UI. |
| `AI:OrganizationId` | (empty) | Optional OpenAI organization ID for billing |
| `AI:DefaultModel` | `gpt-oss:20b` | Default model for new conversations when the user doesn't specify one |
| `AI:MaxTokens` | `0` (provider default) | Max tokens per response. `0` uses the provider's default limit. |
| `AI:RequestTimeoutSeconds` | `300` (5 min) | HTTP timeout for LLM requests. Increase for large models or long prompts. |
| `AI:Context:ContextWindowTokens` | `65536` | Context window in tokens. Must match the Ollama window; also read as module setting `ContextWindowTokens`. |
| `AI:Context:OutputReserveTokens` | `4096` | Tokens reserved for the model's reply. |
| `AI:Context:SafetyMarginTokens` | `2048` | Estimator-error allowance subtracted from the window. |
| `AI:Context:HighWaterTokens` | `45000` | Prompt size at which compaction becomes due (~70% of the window). |
| `AI:Context:LowWaterTokens` | `30000` | Target prompt size after compaction. |
| `AI:Context:MinGrowthSinceCompaction` | `4000` | Minimum growth before another compaction is due. |
| `AI:Context:ToolResultMaxTokens` | `1500` | Maximum tokens returned by a single tool call. |
| `AI:Context:FileExcerptMaxChars` | `5000` | Default size of a file excerpt read by a tool (sized to fit `ToolResultMaxTokens`). |

For Ollama requests the module sends `think=false` by default (overridable per request) and never
sends `num_ctx`: the context window is an Ollama runner setting, and changing it per request would
reload the model. `keep_alive` is likewise left to the server.

### Settings Resolution Order

Settings are resolved with a fallback chain:

1. **Module settings plane** — `ModuleSettings` rows owned by `dotnetcloud.ai`, written by an administrator from **Admin → Modules → AI Assistant → Module settings** and read by the module through the module API. Values marked secret (the API key) are encrypted at rest by the core and are never returned to a browser.
2. **`appsettings.json`** — the module host's own file-based defaults
3. **Built-in defaults** — safe fallback values

Module settings take precedence, so a provider or model change applies on the module's next request without a restart.

---

## Admin Settings

Open **Admin → Modules → AI Assistant**. The **Module settings** panel stores key/value settings for the
module (`Provider`, `ApiBaseUrl`, `ApiKey`, `OrganizationId`, `DefaultModel`, `MaxTokens`,
`RequestTimeoutSeconds`, and the `ContextWindowTokens`, `OutputReserveTokens`, `SafetyMarginTokens`,
`HighWaterTokens`, `LowWaterTokens`, `MinGrowthSinceCompaction`, `ToolResultMaxTokens`,
`FileExcerptMaxChars` context settings). Tick **Secret** for the API key: the value is encrypted with
the core DataProtection key ring and the listing shows only `Secret (set)`.

The same page has a **Capabilities** panel. A module installed from a store package is never granted
its capabilities automatically, so the settings panel only takes effect once **`IModuleSettings`** is
granted there; the grant is audited. A bundled module is granted it from its manifest at startup.

> The old **Admin → Settings** page is not used for AI any more: a sandboxed module cannot read the
> core `SystemSettings` table, and duplicating the values there would create a second source of truth.
> On upgrade the server copies the existing `dotnetcloud.ai` system settings into the module settings
> plane once (credentials as secrets, without overwriting anything already set in the panel) and
> deletes the stale rows, so the values you configured before the upgrade keep working.

Changes take effect immediately after clicking **Save Settings**. Use **Reset to Defaults** to restore built-in values.

---

## Admin mode and administration operations

An administrator can switch a conversation into **Admin mode** from the shield button in the chat
header (visible only to administrators; `POST api/v1/ai/conversations/{id}/mode`). The mode is stored on
the conversation and re-checked on every admin tool call: a conversation summarised or reloaded can
never turn into admin mode on its own.

### Allowlist

The assistant reaches the server only through the `IAdminOperations` capability, which executes a
closed allowlist of named operations with typed arguments (`AdminOperationCatalog` in
`DotNetCloud.Core.Admin`; executed by `DotNetCloud.Admin.Operations`). There is no shell, no
`run(command)` tool and no arbitrary argument string.

| Operation | Kind | Use |
|---|---|---|
| `module.list` | read-only | Installed modules and their lifecycle status |
| `module.info` | read-only | One module's record (version, status, trust tier, grants) |
| `module.verify` | read-only | Check a module's manifest against its persisted record |
| `logs.tail` | read-only | Newest lines (1–200) of the current core log file |
| `version` | read-only | Core version |
| `service.status` | read-only | Uptime and module counts by status |
| `module.start` | mutating, confirmed | Ask the supervisor to start a module |
| `module.stop` | mutating, confirmed | Ask the supervisor to stop a module (required modules are refused) |
| `module.restart` | mutating, confirmed | Ask the supervisor to restart a module |
| `module.rollback` | mutating, confirmed | Roll a module back to its previous version |

Never available through the assistant: `module install/uninstall`, store trust changes, `files
default-content`, `backup`/`restore`, certificates, `setup`, `migrate`, `datastore` and `update`. Use
the CLI or the admin pages for those.

### Confirmation, limits and audit

- **Two-phase mutating operations:** the model only proposes. The tool returns a
  `confirmation_required` proposal; the chat shows **Confirm** and **Decline** bound to the tool-call
  id. Confirm (`POST api/v1/ai/conversations/{id}/confirmations/{toolCallId}` with
  `{"approved":true}`) re-validates the recorded proposal against the allowlist and executes exactly
  that; Decline changes nothing. A decided proposal cannot be replayed (409 `ALREADY_DECIDED`).
- **Limits:** at most 3 administration operations per user message, 30 seconds per operation (a
  hanging operation is cancelled), output capped at 16 000 characters (about 1 500 tokens after the
  tool cap) and credential/connection-string scrubbed before the model sees it.
- **Audit:** every call — including refusals (non-administrator, unknown operation, invalid
  arguments, policy refusal, timeout) — writes one audit row (`AdminOperationExecuted` or
  `AdminOperationDenied`) with the module id, operation, target module and outcome. Confirming or
  declining is audited from the AI module side as well.
- **Isolation:** mode separation is enforced in code — in admin mode the file and table tools are not
  offered, and `admin.operation` is not offered outside admin mode or to a non-administrator.
- The AI module never receives the core config directory, the database connection or a token: it only
  calls the core's `ExecuteAdminOperation` RPC with the user's assertion.
- The CLI (`dotnetcloud module …`) remains the human path with the same handlers. It has not been
  rewired onto the library yet; its behaviour is unchanged.

---

## Context Management

The prompt is budgeted in **tokens**, not characters. Before each model call the module reserves
`OutputReserveTokens` for the reply and `SafetyMarginTokens` for estimator error, then fits the
conversation history into whichever is smaller: `HighWaterTokens` or the remaining window. Older
messages are dropped first; if the newest message alone exceeds the budget it is truncated and a
notice is appended to its content.

Token usage reported by the provider is persisted per assistant message (`PromptTokens`, from
Ollama's `prompt_eval_count`; `TokenCount`, from `eval_count`) and the conversation keeps the last
prompt count as `ContextTokens` for the next turn's projection. User messages store an estimated
`TokenCount` until the next request re-baselines the conversation.

The remaining context settings (`LowWaterTokens`, `MinGrowthSinceCompaction`, `ToolResultMaxTokens`,
`FileExcerptMaxChars`) are the thresholds used by compaction and tools.

### Compaction

When the projected next prompt exceeds `HighWaterTokens`, old exchanges are compacted into a
rolling summary (at most 1 000 tokens) and a code-assembled session-state block (at most 600 tokens),
keeping the newest exchanges verbatim up to `LowWaterTokens`. A durable watermark
(`SummaryThroughMessageId`) records the last summarised message; when the context is rebuilt, messages
at or before that watermark are replaced by the summary and session-state block.

Compaction is only triggered at four allowed points:

1. **Task boundary** after the answer is delivered — enqueued on the background queue lane (60 s cap)
   so it never delays the streaming answer.
2. **Top of an agent-loop iteration** — before the next model call, never between a tool call and its
   result.
3. **Natural task completion** — compacts to `LowWaterTokens` when the goal is reached or abandoned.
4. **Ollama context-length fallback** — hard-drops the oldest exchanges to `LowWaterTokens` and retries
   the model call once.

Compaction is skipped when growth since the last compaction is below `MinGrowthSinceCompaction`. If a
summary does not reduce the context by at least 20 %, the module hard-drops the oldest exchanges
instead and logs a warning. The summary is produced with `think=false`, temperature 0.2 and a
1 000-token output cap; it is never appended to the conversation history.

### Context visibility

The chat header always shows the server-computed usage against the window, for example
`Context: 12,480 / 65,536 tokens (19 %)`, with a slim bar and a tick at `HighWaterTokens`; the bar
changes colour at 70 % of the window. After compaction the number drops and a small **compacted**
chip shows the new size; once a rolling summary exists the indicator explains itself on hover
("older turns are summarised to keep the chat fast"). `GET api/v1/ai/conversations/{id}` and
`GET api/v1/ai/conversations/stats?conversationId={id}` return `contextTokens`,
`contextWindowTokens`, `highWaterTokens`, `compactionState` (`idle` | `queued` | `running`),
`summaryThroughMessageId` and `canCompact`; a `status: "context"` SSE frame is sent before and
after generation so the indicator updates live. While a compaction runs the chat shows
"Compacting conversation context…" and the user's next message simply queues.

**Compact now** (`POST api/v1/ai/conversations/{id}/compact`) queues the same background job
regardless of the high-water threshold, returns its queue position and is disabled while a
compaction is queued/running or when there is nothing to compact (409 `COMPACTION_IN_PROGRESS` or
`NOTHING_TO_COMPACT`).

---

## Ollama Setup

### Installing Ollama

Ollama is the recommended provider for self-hosted deployments. Install on the same server as DotNetCloud or on a dedicated GPU server on your LAN.

```bash
# Linux
curl -fsSL https://ollama.com/install.sh | sh

# Verify installation
ollama --version
```

### Pulling Models

```bash
# Recommended general-purpose models
ollama pull llama3:8b          # Fast, good for most tasks
ollama pull llama3:70b         # High quality, needs ≥48 GB VRAM
ollama pull mistral:7b         # Fast alternative
ollama pull phi3:14b           # Microsoft Phi-3

# List available models
ollama list
```

### Network Access

If Ollama runs on a separate machine, configure it to listen on all interfaces:

```bash
# /etc/systemd/system/ollama.service.d/override.conf
[Service]
Environment="OLLAMA_HOST=0.0.0.0:11434"
```

Then set `AI:Ollama:BaseUrl` to `http://<ollama-host>:11434/` in DotNetCloud.

### GPU Recommendations

| Model Size | Minimum VRAM | Recommended GPU |
|---|---|---|
| 7B–8B parameters | 8 GB | RTX 3070 / RTX 4060 Ti |
| 13B–14B parameters | 16 GB | RTX 4080 / A4000 |
| 30B–34B parameters | 24 GB | RTX 4090 / A5000 |
| 70B parameters | 48 GB+ | A6000 / 2× RTX 4090 |

CPU-only inference is supported but significantly slower. Ollama automatically uses GPU when available.

---

## Database

The AI module owns an isolated data store (`dataStore: "isolated"`): the core provisions a dedicated
schema and database principal for it, and the module applies its own migrations there. It never
opens the core database, and no other module can read its tables. The model and both provider
migration sets are schema-neutral — the provisioned connection string's `search_path` (PostgreSQL)
or default schema (SQL Server) decides where the tables and `__EFMigrationsHistory` land.

### Key Tables

| Table | Purpose |
|---|---|
| `Conversations` | Chat conversations: owner, title, model, mode (`normal`/`admin`), system prompt, timestamps, context token baseline, rolling summary/watermark, soft-delete |
| `ConversationMessages` | Messages within conversations: role (incl. `tool`), content, tool calls / tool-call id / tool name, token count, prompt token count, timestamp |

### Migrations

The AI module manages its own migrations:

```bash
dotnet ef migrations add <MigrationName> \
  --project src/Modules/AI/DotNetCloud.Modules.AI.Data \
  --context AiDbContext

dotnet ef database update --context AiDbContext
```

### Data Isolation

- Each conversation is owned by a single user (`OwnerId`)
- All queries are filtered by owner — users cannot see each other's conversations
- Deleted conversations are soft-deleted (`IsDeleted` flag) and can be recovered

---

## API Endpoints

The AI module exposes a REST API on port configured in the host. Base route: `/api/ai`

| Method | Endpoint | Purpose |
|---|---|---|
| `POST` | `/api/ai/conversations` | Create a new conversation |
| `GET` | `/api/ai/conversations` | List all conversations for the current user |
| `GET` | `/api/ai/conversations/{id}` | Get a conversation with its messages |
| `DELETE` | `/api/ai/conversations/{id}` | Soft-delete a conversation |
| `POST` | `/api/ai/conversations/{id}/messages` | Send a message (full response) |
| `POST` | `/api/ai/conversations/{id}/messages/stream` | Send a message (streaming SSE) |
| `GET` | `/api/ai/models` | List available models from the configured provider |
| `GET` | `/api/ai/health/ollama` | Health check for Ollama connectivity |
| `POST` | `/api/ai/conversations/{id}/mode` | Switch `normal` / `admin` mode (admin only) |
| `POST` | `/api/ai/conversations/{id}/confirmations/{toolCallId}` | Confirm or decline a proposed mutating admin operation |
| `GET` | `/api/v1/me` | Acting user id and `isAdministrator` |
| `GET` | `/` | Module info (name, version, status) |

All endpoints require authentication. Conversation endpoints enforce per-user ownership.

---

## Cross-Module Integration (not implemented)

The core defines an `ILlmProvider` capability, but **no module implements it and the AI module does not
expose it**. Cross-module AI features therefore are not available today:

| Module | Planned AI use case |
|---|---|
| **Notes** | Summarize, expand, translate, grammar check |
| **Chat** | Message summarization, smart replies |
| **Files** | Content summarization, document Q&A |
| **Email** | Draft replies, summarize threads |

Delivering these requires a core-brokered provider capability (module API surface + consent), not a
direct module-to-module call, which the sandbox forbids.

---

## Events

The AI module publishes events that other modules can subscribe to:

| Event | Payload | Purpose |
|---|---|---|
| `ConversationCreatedEvent` | `ConversationId`, `OwnerId`, `Model` | Published when a new conversation is created |
| `ConversationMessageEvent` | `ConversationId`, `OwnerId`, `Role`, `TokenCount` | Published when a message is added |

---

## Health Monitoring

### Health Check Endpoint

```
GET /api/ai/health/ollama
```

Returns `{ "status": "healthy" }` or `{ "status": "unhealthy" }` based on Ollama connectivity.

### Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| "Ollama is not reachable" | Ollama service not running or wrong URL | Verify `ollama serve` is running; check `AI:Ollama:BaseUrl` |
| "Failed to load AI assistant" | Module can't connect to Ollama on startup | Check firewall rules; ensure Ollama listens on the configured interface |
| Slow responses | Model too large for available VRAM | Use a smaller model or add GPU resources |
| Timeout errors | `RequestTimeoutSeconds` too low | Increase timeout in admin settings; large models need longer |
| "No models available" | No models pulled in Ollama | Run `ollama pull <model-name>` on the Ollama host |
| Cloud API errors | Invalid API key or quota exceeded | Verify API key in admin settings; check provider dashboard for quota |

### Logs

AI module logs are written via Serilog with the `DotNetCloud.Modules.AI` source context. Check structured logs for:

- `Failed to initialize AI assistant page` — startup connectivity issues
- `Failed to create conversation` — database or auth errors
- `Ollama health check failed` — provider connectivity
- `Streaming error` — mid-response failures
