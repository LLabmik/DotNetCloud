# DotNetCloud AI Assistant Module

> **Module ID:** `dotnetcloud.ai`  
> **Version:** 2.1.0  
> **Status:** Sandboxed module (Track C) — process-isolated, own data store, module-hosted UI  
> **License:** AGPL-3.0-or-later

---

## Overview

The AI Assistant module provides LLM-powered conversational AI within DotNetCloud. Users can have multi-turn chat conversations with large language models, with full conversation history and streaming responses. The current implementation talks to an **Ollama-compatible endpoint** (local or LAN). Cloud-provider clients (OpenAI, Anthropic) are not implemented yet.

## Key Features

| Feature | Description |
|---|---|
| **Multi-Turn Chat** | Persistent conversations with full message history |
| **Streaming Responses** | Token-by-token streaming via Server-Sent Events for real-time feedback |
| **Provider** | Ollama-compatible endpoint configured by the administrator |
| **Model Selection** | Per-conversation model choice from available models |
| **Conversation Management** | Create, rename (double-click), delete, list conversations |
| **Per-User Isolation** | All conversations are private — users only see their own chats, and the acting user always comes from the core-signed assertion |
| **Markdown Rendering** | Assistant responses rendered by the module's escaping markdown renderer |
| **Copy Support** | Copy responses as raw Markdown or rich formatted text |
| **System Prompts** | Optional per-conversation behavior customization via API |
| **Soft Delete** | Conversations are soft-deleted for recovery by administrators |
| **Token Accounting** | Provider `prompt_eval_count` / `eval_count` persisted per assistant message; conversation context baseline; token-based prompt budget with newest-message truncation notice |
| **Context Compaction** | Four compaction trigger points, code-assembled session-state block, rolling summary with durable watermark, background queue lane and hard-drop fallback |
| **Context Visibility** | Chat-header usage indicator with high-water tick and 70 % colour shift, live SSE `context` frames, compacted chip, "Compacting conversation context…" progress and the **Compact now** button (`POST /conversations/{id}/compact`) |
| **Tool Calling** | Server-side tool loop: Core tool DTOs, Ollama `tools` round-trip, capped schema surface (≤ 12 tools / ≤ 2 000 tokens), result trimming with continuation hint, persisted tool calls/results and `tool_call` SSE status frames. Read tools (`files.search`, `files.list`, `files.get_meta`, `files.read`, `files.read_many`, `files.read_document`, `files.sheet`, `files.search_content`) run through `IFileDirectory` with `files:read` consent, per-access audit and untrusted `<document>` wrapping; each message has a 6-read content budget. Write tools (`files.create`, `files.append`, `files.update`) run through `IFileWriter` with `files:write` consent and must be confirmed by the user before anything is written |
| **Admin Mode & Tools** | Administrators can switch a conversation to admin mode (`PATCH /conversations/{id}/mode`; stored on the conversation, re-checked every call). Admin mode advertises five grouped tools — `admin.module` (list/info/verify/start/stop/restart/rollback), `admin.logs` (tail), `admin.system` (version, service.status, status, component.status/restart, datastore.status/provision/rotate) and `admin.maintenance` (files.default_content.*, backup.manifest/create) — plus the `admin.cli.help` discovery tool generated from the operation catalogue, all through the privileged `IAdminOperations` capability. Read-only calls run directly; mutating calls propose a confirmation that executes only after the user presses **Confirm** (`admin_confirmation` SSE frame). Destructive operations (`module.uninstall`, `datastore.destroy`, `backup.restore`) are not offered. ≤ 3 operations per message, 30 s timeout, one audit row per call |
| **Admin Settings** | Provider, model and limit configuration in the core's module settings plane (module admin page); the API key is encrypted at rest |
| **Health Monitoring** | Built-in Ollama health check endpoint |
| **Own UI** | The module serves its own app (framed at `/apps/dotnetcloud.ai/`) and a Home-page widget |

## Architecture

The AI module follows the standard DotNetCloud module architecture with six projects:

```
src/Modules/AI/
├── DotNetCloud.Modules.AI/                # Domain contracts: models, service interfaces, lifecycle
│   ├── Models/                            # Conversation, ConversationMessage entities
│   └── Services/                          # IAiChatService, IOllamaClient, IAiSettingsProvider
├── DotNetCloud.Modules.AI.Data/           # EF Core, AiDbContext, service implementations
├── DotNetCloud.Modules.AI.Data.SqlServer/ # SQL Server migrations
├── DotNetCloud.Modules.AI.Host/           # Sandboxed host: gRPC + REST
│   ├── Controllers/                       # AiChatController (REST API)
│   └── Services/                          # AiHealthCheck, AiSettingsProvider, AiUserErasureHandler
├── DotNetCloud.Modules.AI.Web/            # Module UI (Blazor WebAssembly)
├── DotNetCloud.Modules.AI.Web.Services/   # Browser-side services
└── manifest.json                          # Manifest v2 (isolated store, erasure, UI + widget)
```

### Process Isolation

The AI module runs as a separate process launched by the core supervisor, reachable only over a
per-module Unix socket / named pipe with a per-launch module credential. User identity arrives as a
short-lived core-signed assertion (`dnc-user-assertion`); the module has no cookie scheme and never
opens the core database.

## Core Abstractions

### DTOs (`DotNetCloud.Core.AI`)

| Type | Purpose |
|---|---|
| `LlmMessage` | Single message in an LLM conversation (role + content, plus optional tool calls / tool call id / tool name) |
| `LlmRequest` | LLM API request: model, messages, streaming flag, temperature, max tokens, system prompt, optional thinking override and tool definitions |
| `LlmResponse` | Full completion response with prompt/eval token counts, duration and finish reason |
| `LlmResponseChunk` | Streaming chunk with partial content, done flag, tool calls and final prompt/eval token counts |
| `LlmToolDefinition` | Tool schema advertised to the model (name, description, JSON parameters schema) |
| `LlmToolCall` | Tool invocation requested by the model (server-side id, tool name, JSON arguments) |
| `LlmModelInfo` | Available model metadata: ID, name, provider, size, parameter count |

### Capability Interface

| Interface | Tier | Purpose |
|---|---|---|
| `ILlmProvider` | Restricted | Core LLM abstraction declared by `DotNetCloud.Core`; **no module implements it yet**, so cross-module AI is not available |

## API Reference

Base route: `/api/v1/ai`

| Method | Endpoint | Description |
|---|---|---|
| `POST` | `/api/v1/ai/conversations` | Create a new conversation (title, model, system prompt) |
| `GET` | `/api/v1/ai/conversations` | List all conversations for the authenticated user |
| `GET` | `/api/v1/ai/conversations/{id}` | Get a conversation with all messages and context usage (`contextTokens`, `contextWindowTokens`, `highWaterTokens`, `compactionState`, `summaryThroughMessageId`, `canCompact`) |
| `GET` | `/api/v1/ai/conversations/stats` | Conversation count/last activity; pass `?conversationId={id}` to include that conversation's context usage |
| `POST` | `/api/v1/ai/conversations/{id}/compact` | Queue a manual context compaction (returns the queue position; 409 when busy or nothing to compact) |
| `PATCH` | `/api/v1/ai/conversations/{id}/mode` | Change the conversation mode (`chat` or `admin`; switching to `admin` requires the Administrator role — 403 otherwise) |
| `POST` | `/api/v1/ai/conversations/{id}/admin-confirmations/{toolCallId}/confirm` | Confirm and execute the exact stored administration proposal bound to that tool-call id |
| `POST` | `/api/v1/ai/conversations/{id}/admin-confirmations/{toolCallId}/decline` | Decline the proposal without executing anything |
| `POST` | `/api/v1/ai/conversations/{id}/file-write-confirmations/{toolCallId}/confirm` | Confirm and execute the exact stored file-write proposal bound to that tool-call id |
| `POST` | `/api/v1/ai/conversations/{id}/file-write-confirmations/{toolCallId}/decline` | Decline the file-write proposal without writing anything |
| `DELETE` | `/api/v1/ai/conversations/{id}` | Soft-delete a conversation |
| `POST` | `/api/v1/ai/conversations/{id}/messages` | Send a message and get a full response |
| `POST` | `/api/v1/ai/conversations/{id}/messages/stream` | Send a message and get a streaming SSE response |
| `GET` | `/api/v1/ai/models` | List available models from the configured provider |
| `GET` | `/api/v1/ai/health/ollama` | Health check for Ollama connectivity |

### Streaming Response Format

The streaming endpoint uses Server-Sent Events:

```
data: {"content":"Hello","done":false,"evalCount":null}

data: {"content":" there","done":false,"evalCount":null}

data: {"content":"!","done":true,"evalCount":42}

data: [DONE]
```

Two non-content status frames are emitted alongside the stream:

- `{"status":"context","contextTokens":…,"contextWindowTokens":…,"highWaterTokens":…,"compactionState":"idle|queued|running","summaryThroughMessageId":…,"canCompact":true|false}` — sent before generation starts and again after it ends.
- `{"status":"compacting"}` — emitted when a compaction is queued or running for the conversation.
- `{"status":"queued","position":1,"total":2}` — emitted while the request waits for the inference queue.
- `{"status":"admin_confirmation","adminConfirmationRequired":true,"adminConfirmationId":"…","adminOperation":"module.restart","adminOperationSummary":"Restart module 'dotnetcloud.files'"}` — emitted when a mutating administration operation awaits the user's confirmation. The UI shows **Confirm** / **Decline** bound to `adminConfirmationId`.
- `{"status":"file_write_confirmation","fileWriteConfirmationRequired":true,"fileWriteConfirmationId":"…","fileWriteAction":"append","fileWriteFileName":"Test.txt","fileWriteSummary":"Append 42 characters to 'Test.txt'"}` — emitted when a file write awaits the user's confirmation. The UI shows **Confirm** / **Decline** bound to `fileWriteConfirmationId`.
- `{"status":"consent_required","consentScopes":["files:read"]}` — emitted when the user has not yet approved the consent scope a tool needs (`files:read` or `files:write`).

Context values are computed server-side only; the browser never derives them from text length.

## Events

The manifest declares no published or subscribed events (`"publishes": [], "subscribes": []`).

## Capabilities

| Capability | Usage |
|---|---|
| `IAuditLogger` | Audit AI operations, including one row per file-tool access |
| `IModuleSettings` | Read and write module-scoped settings |
| `IFileDirectory` | File listing, metadata, text excerpts, document/sheet extraction and content search for the assistant's read tools (owns `files:read` consent) |
| `IFileWriter` | Create, append and rewrite the acting user's text files for `files.create`/`files.append`/`files.update` (owns `files:write` consent; every write is confirmed by the user first) |
| `IAdminOperations` | Privileged allowlisted administration operations (module lifecycle, logs, system/component/data-store status, default content, backups) for admin-mode conversations. **Not declared in the manifest**: an administrator grants it in the module's Capabilities panel, and every call is re-checked for the acting user's Administrator role |

**Consent scopes:** `files:read`, `files:write`. An administrator must grant `IFileDirectory` (and
`IFileWriter` for writes); each user then approves `files:read` before the assistant can read their
files, and `files:write` before it can propose writes. A refusal returns the consent message and an
SSE `consent_required` frame that asks the shell for the missing scope, rather than an error. The
underlying file listing respects `scope=own|shared|visible` (user/team/group shares, folder
inheritance, expiry) and never reveals whether an inaccessible node exists. Writes always target the
acting user's **own** files; shared/visible folders are read-only.

`IAdminOperations` has no user-consent scope: the Administrator role is the per-call grant, and the
capability itself must be granted to `dotnetcloud.ai` by an administrator. Without it every admin
tool answers `CAP_NOT_GRANTED`; a non-administrator never receives the admin tool schemas.

## Cross-Module Integration (not implemented)

`ILlmProvider` exists in the core as a contract, but no module implements or consumes it yet:

| Module | Planned use case |
|---|---|
| **Notes** | Summarize, expand, translate, grammar check |
| **Chat** | Message summarization, smart replies |
| **Files** | Content summarization, document Q&A |
| **Email** | Draft replies, summarize threads |

## Database

The AI module uses its own `AiDbContext` (separate from `CoreDbContext`).

| Table | Purpose |
|---|---|
| `Conversations` | Chat conversations: owner, title, model, mode (`chat`/`admin`), system prompt, timestamps, context token baseline, rolling summary/watermark, soft-delete flag |
| `ConversationMessages` | Messages: role (system/user/assistant/tool), content, token count, prompt token count, optional tool call JSON / tool call id / tool name, timestamp |
| `AdminOperationConfirmations` | Pending/decided confirmation proposals for mutating administration operations: conversation, tool-call id binding, operation, typed arguments, status, outcome, expiry |
| `FileWriteConfirmations` | Pending/decided confirmation proposals for file writes (`create`/`append`/`update`): conversation, tool-call id binding, action, target node/parent + file name, MIME type, UTF-8 payload, payload hash, status, outcome, expiry |

## Documentation

| Document | Audience | Path |
|---|---|---|
| Admin Configuration Guide | Administrators | [docs/admin/AI_ASSISTANT.md](../admin/AI_ASSISTANT.md) |
| User Guide | End users | [docs/user/AI_ASSISTANT.md](../user/AI_ASSISTANT.md) |
| Architecture | Developers | [docs/architecture/ARCHITECTURE.md](../architecture/ARCHITECTURE.md) (Section 8) |

## Tests

| Test File | Coverage |
|---|---|
| `AiModuleTests.cs` | Module lifecycle, manifest, event subscriptions |
| `OllamaClientTests.cs` | HTTP client: health check, chat requests, thinking/window options, streaming prompt counts, tool schema/history round-trip, tool-call response parsing, error handling |
| `AiChatServiceTests.cs` | Service: conversations, ownership isolation, token accounting, prompt budget and truncation, tool-call agent loop (non-streaming and streaming), message persistence |
| `AiToolExecutorTests.cs` | Tool executor: schema count/token caps, unavailable-tool filtering, result trimming with offset hints, invalid arguments, generic failure handling |
| `FileToolsTests.cs` | AI file tools: list/search/get_meta/read, scope forwarding, fail-closed not-found/permission answers, binary/large-file refusal, 32 000-character read bound, untrusted wrapping, per-access audit and consent-required/capability errors |
| `AiAdminToolsTests.cs` | Administration tools: mode/role gating, three-per-message budget, capability errors, confirmation-only mutating tools, confirm/decline/expiry/foreign-user semantics, audit rows and chat-service role resolution/confirmation forwarding |
| `AiAdminGroupedToolsTests.cs` | Grouped admin tools: operation catalogue validation, cross-group refusal, component/module arguments, mutating confirmation, `admin.cli.help` coverage and the admin-mode schema cap |
| `FileWriteToolsTests.cs` | Write tools: propose → confirm executes once, decline/expire never writes, payload hash re-check, budget, bounds, read-only/binary refusals, audit rows and chat-service wiring |
| `FileContentToolsTests.cs` | Content tools: `files.read_document`, `files.sheet` (list/range), `files.search_content`, `files.read_many`, consent/capability mapping and the 11-tool chat schema cap |
| `AiTokenEstimatorTests.cs` | Planning token estimator for prose and structured output |
| `AiSettingsProviderTests.cs` | Context settings resolution (module plane, configuration, defaults) |
| `AiContextManagerTests.cs` | Compaction triggers, summary/watermark durability, hard-drop fallback, atomic message pairs and session state |
| `AiCompletionQueueTests.cs` | FIFO serialization, queue positions, cancellation, background compaction lane and background position reporting |
| `AiChatControllerContextTests.cs` | Context usage fields on conversation/stats payloads, `/compact` queue position and 409 responses |
