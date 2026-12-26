# DotNetCloud AI Assistant Module

> **Module ID:** `dotnetcloud.ai`  
> **Version:** 2.0.4  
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
| `LlmMessage` | Single message in an LLM conversation (role + content) |
| `LlmRequest` | LLM API request: model, messages, streaming flag, temperature, max tokens, system prompt, optional thinking override |
| `LlmResponse` | Full completion response with prompt/eval token counts and duration |
| `LlmResponseChunk` | Streaming chunk with partial content, done flag and final prompt/eval token counts |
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

Context values are computed server-side only; the browser never derives them from text length.

## Events

The manifest declares no published or subscribed events (`"publishes": [], "subscribes": []`).

## Required Capabilities

## Capabilities

| Capability | Usage |
|---|---|
| `IAuditLogger` | Audit AI operations |
| `IModuleSettings` | Read and write module-scoped settings |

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
| `Conversations` | Chat conversations: owner, title, model, system prompt, timestamps, context token baseline, rolling summary/watermark, soft-delete flag |
| `ConversationMessages` | Messages: role (system/user/assistant), content, token count, prompt token count, timestamp |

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
| `OllamaClientTests.cs` | HTTP client: health check, chat requests, thinking/window options, streaming prompt counts, error handling |
| `AiChatServiceTests.cs` | Service: conversations, ownership isolation, token accounting, prompt budget and truncation, message persistence |
| `AiTokenEstimatorTests.cs` | Planning token estimator for prose and structured output |
| `AiSettingsProviderTests.cs` | Context settings resolution (module plane, configuration, defaults) |
| `AiContextManagerTests.cs` | Compaction triggers, summary/watermark durability, hard-drop fallback, atomic message pairs and session state |
| `AiCompletionQueueTests.cs` | FIFO serialization, queue positions, cancellation, background compaction lane and background position reporting |
| `AiChatControllerContextTests.cs` | Context usage fields on conversation/stats payloads, `/compact` queue position and 409 responses |
