# Changelog

All notable changes to the AI Assistant module are documented here.

## 2.2.0

File write tools behind confirmation, richer file content access and grouped administration tools.

- **File write tools.** `files.create`, `files.append` and `files.update` propose a plain-text write
  to the acting user's own files through the new `IFileWriter` capability and the `files:write`
  consent scope. Nothing is written until the user presses **Confirm** in the chat UI: the exact
  resolved payload is stored server-side (15-minute TTL, tool-call bound, payload hash re-checked)
  and uploaded as a new file version. Declining or expiry writes nothing. At most three writes per
  user message; 256 KB payload cap, 32 000-character append/replace cap, 2 MB rewrite cap. No delete.
- **Richer file content.** `files.read_document` reads extracted text from PDF/DOCX/PPTX/ODT/RTF/HTML
  and spreadsheets via a core-brokered `ExtractFileText` RPC; `files.sheet` reads a bounded range of a
  spreadsheet; `files.search_content` searches file content via the existing full-text index
  (`SearchContent` RPC); `files.read_many` reads up to six files in one call. All ride `IFileDirectory`
  + `files:read` and are wrapped as untrusted content.
- **Administration tools.** The per-operation `admin.*` tools are replaced by grouped domain tools
  (`admin.module`, `admin.logs`, `admin.system`, `admin.maintenance`) plus an `admin.cli.help`
  discovery tool, all admin-mode only and generated from the same allowlist the core validates. The
  allowlist gains read-only status operations and confirmed mutating operations; destructive
  operations (uninstall, datastore destroy, backup restore) are not offered.
- **Schema.** `FileWriteConfirmations` table (PostgreSQL and SQL Server migrations).
- **gRPC / SSE.** `file_write_confirmation` frame and confirm/decline endpoints; gRPC chunk fields
  for the file-write confirmation.

## 2.1.0

Tool calling, token-budgeted context management and an administrator-only mode.

- **Context management.** Prompts are budgeted in tokens (replacing the 48 000-character budget);
  provider `prompt_eval_count` is persisted per message and the conversation keeps the last prompt
  count as its baseline. Old exchanges compact into a rolling summary and a code-assembled
  session-state block with a durable watermark on the queue's background lane, and the chat header
  shows current usage, a high-water tick and **Compact now**.
- **Tool calling.** Server-side agent loop with capped tool schemas and result trimming. Read-only
  file tools (`files.search`, `files.list`, `files.get_meta`, `files.read`) run through
  `IFileDirectory` with `files:read` consent, per-access audit, bounded reads and untrusted
  `<document>` wrapping.
- **Admin mode.** An administrator can switch a conversation to admin mode and use the allowlisted
  administration tools (`admin.module.*`, `admin.logs.tail`, `admin.version`,
  `admin.service.status`) that call the privileged `IAdminOperations` capability. Mutating
  operations require explicit **Confirm** in the chat UI (`admin_confirmation` frame, 15-minute
  expiry, tool-call bound); every call is audited, at most three operations per user message and a
  30 s timeout.
- **Schema.** `Conversation.Mode` and the `AdminOperationConfirmations` table (PostgreSQL and SQL
  Server migrations).
- **gRPC.** `AiGrpcService` resolves the acting user from the module assertion (payload `user_id`
  fields removed) and carries tool-call, consent and admin-confirmation frames.

## 2.0.5

Health-probe hardening; no behaviour change when Ollama is reachable.

- **Ollama probe bounded at 2 seconds.** `AiHealthCheck` now runs the Ollama
  reachability probe under its own 2-second linked `CancellationTokenSource`
  (`DefaultOllamaProbeTimeout`) instead of waiting on the caller's token. When
  Ollama is unreachable the probe answers `Degraded` in ~2 s; previously it ran
  until the supervisor's 5-second probe deadline cancelled it at ~5.01 s, so
  the supervisor never saw `Degraded` and counted the timeout as `Unhealthy`
  (restarting the healthy host until the restart budget was exhausted).

## 2.0.4

Packaging only; the module behaves the same. The two-RID `.dncpkg` drops from 60.7 MB to 42.4 MB.

- **No pre-compressed copies.** The Blazor WebAssembly bundle no longer carries the `.br`/`.gz`
  variants of every `_framework` file. The host serves `wwwroot` with `UseStaticFiles`, which asks
  for the originals, so the copies were never requested — and the host re-compressed everything it
  published.
- **No server-only dependencies in a browser build.** The module SDK no longer declares EF Core and
  its providers, ASP.NET Identity, OpenIddict, BouncyCastle and the PKCS package as package
  dependencies: a NuGet dependency group is per target framework, so a WebAssembly consumer restored
  them too. The host and data projects reference what they need themselves.

## 2.0.1

The framed UI is now a Blazor WebAssembly app rather than a hand-written JavaScript page, and it was
verified in a browser against a live deploy before publication.

- **UI re-platformed.** The host serves the module's Blazor WebAssembly app (`_framework` included)
  from `wwwroot/`, so the assistant is built from the same components as the rest of the product
  instead of a parallel JavaScript implementation. The SDK bridge is linked in before Blazor starts,
  so every `HttpClient` call carries the frame ticket. No npm packages.
- **Frame plumbing.** Theme and locale changes from the shell, the in-frame title, toasts and consent
  prompts go through the SDK bridge; the streaming client and the markdown renderer are registered in
  the frame's own container.
- **Verified live** on a dev deploy: the framed app renders the assistant, the Home widget loads with
  no failed requests, the shell's theme toggle reaches the frame without a remount, and the configured
  model is read from the module settings plane rather than `appsettings.json`.

## 2.0.0

Track C: the module leaves the core and runs as a sandboxed host with its own UI and widget.

- **Data plane.** `AiDbContext` and both provider migration sets are schema-neutral; the host
  self-migrates into the schema the core provisions (`dataStore: "isolated"`). Migrations keep their
  original ids, so an adopted install's history stays valid.
- **Sandboxed host.** `module.json` topology, a module-private DataProtection ring under
  `DOTNETCLOUD_MODULE_DATA_DIR`, the scoped connection string, no cookie scheme, and an exception
  filter that turns a missing assertion into 401 instead of 500. The host no longer opens the core
  database.
- **Settings moved to the module settings plane.** The provider, base URL, model, limit and API-key
  settings used to be core `SystemSettings` read through `IAdminSettingsService`. They now live in
  the core's module settings plane (`dotnetcloud.ai`), written from the module's admin page and read
  through `GetSetting`; the API key is encrypted at rest and never returned by a listing. The
  obsolete `dotnetcloud.ai` system-setting seeds were removed so there is one source of truth.
- **Module-hosted UI.** The module serves `wwwroot/index.html` + `assets/ai-ui.js` (streaming chat,
  conversation list with rename/delete, queue position, thought-process block, abort, copy as
  markdown/formatted, in-frame help) and `wwwroot/widget/` for the Home-page card. Model output is
  rendered by an escaping markdown renderer that only creates text nodes and a fixed element set.
- **New REST endpoint.** `GET api/v1/ai/conversations/stats` answers the widget using the asserted
  user, replacing the old gRPC shape that took a user id from the payload.
- **Least privilege.** The manifest declares only `IAuditLogger` and `IModuleSettings` (the settings
  plane it reads configuration through) and no consent scopes; the four capabilities and two events
  the old manifest claimed were never used and are gone.
- **Erasure.** `AiUserErasureHandler` deletes the user's conversations (including soft-deleted ones)
  and their messages, idempotently per request id.
- **Decoupled.** No `Core.Server`, `UI.Web` or CLI reference remains; the in-core chat page, admin
  settings component, help page and Blazor widget project are deleted, and the library is a plain
  class library.

## 1.x

- Core-hosted module: Blazor chat page inside `Core.Server`, core-managed `ai` schema, settings read
  from core `SystemSettings`, gRPC `AiService` used by the Blazor page and the Home widget.

## 1.0.0

- Initial release: chat conversations, streaming responses through Ollama, model selection display.
