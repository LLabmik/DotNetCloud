# AI Assistant — access and tools expansion plan

> **Status:** Implemented (2026-12-26) — Parts A–D code complete with automated tests green; live
> verification (pack `dotnetcloud.ai` 2.2.0, grant `IFileWriter`, approve `files:write`, end-to-end
> chat checks) still pending.
> **Scope:**
> - **Part A** — file write tools (`files.create`, `files.append`, `files.update`) behind `IFileWriter` +
>   `files:write` consent with a two-phase user confirmation.
> - **Part B** — expanded admin CLI access for the assistant (discovery tool, grouped admin tools, a wider
>   allowlist of the Admin CLI console's in-process operations, risk tiers).
> - **Part C** — user-assertion **renewal** so flows that outlive the 60 s assertion lifetime (long streams,
>   queued completions, tool loops) keep working — core + SDK, not AI-only.
> - **Part D** — richer file content access: document extraction (PDF/DOCX), spreadsheets (XLSX/XLS/ODS),
>   content search (instead of name-only search) and cross-file reads.
>
> **Module:** `dotnetcloud.ai` 2.1.0 → 2.2.0 (`src/Modules/AI`) · sandboxed, isolated data store,
> process-isolated host · store-managed module.
> **Related:** [AI_CONTEXT_AND_ACCESS_PLAN.md](AI_CONTEXT_AND_ACCESS_PLAN.md),
> [modules/AI_ASSISTANT.md](modules/AI_ASSISTANT.md),
> [modules/MODULE_SECURITY.md](modules/MODULE_SECURITY.md),
> [modules/SHARING.md](modules/SHARING.md),
> [modules/MODULE_PACKAGING.md](modules/MODULE_PACKAGING.md).

---

## Part A — file write tools (create / append / update)

## 0. Problem

AI 2.1.0 ships **read-only** file tools (`files.search`, `files.list`, `files.get_meta`, `files.read`)
behind `IFileDirectory` + `files:read`. Asking the assistant to change a file —

> *"Add a test message to Test.docx"*

— is answered *"I don't have the ability to edit or write to your files"*, because there is no write
tool, the module manifest does not declare `IFileWriter`, and no `files:write` consent exists.

**Goal.** Let the assistant create and change the acting user's files through the Files module — with
the same security posture as the read tools (capability grant + per-user consent + audit + untrusted
wrapping), plus an **explicit user confirmation** before anything is written, because model output can
be steered by untrusted document content.

## 1. Decisions

| #   | Decision                 | Choice |
| --- | ------------------------ | ------ |
| D1  | Authorisation            | Restricted capability **`IFileWriter`** (admin grant, store modules stay `Pending` by default) + per-user consent **`files:write`** — exactly the `IFileDirectory` / `files:read` pattern. Core already maps `IFileWriter → [files:write]` (`ModuleCapabilityScopes`) and `ModuleFileAccessService.SaveAsync` already calls `RequireConsentAsync(FilesWrite)`. |
| D2  | Mutations need a confirm | **Two-phase, tool-call-bound confirmation** (same shape as admin-mode mutating ops): the tool proposes, the UI shows a prompt, nothing is written until the user presses **Confirm**. Declined or expired proposals never execute. |
| D3  | Write transport          | Core `ModuleApi/UploadFile` via `IDncModuleApi.UploadFileAsync(parentId, fileName, contentType, stream)`. The Files module treats a same-name upload in the same folder as a **new version of the existing node** (and creates a node when none exists), so both "create" and "update content" ride one RPC. |
| D4  | Content scope, v1        | **Plain-text only** (the same text/MIME gate the read tool uses). Binary / archive / media files are refused in v1 (see D6 for `.docx`). |
| D5  | Addressing               | Node id for existing files (`files.append`, `files.update`); `parentId` + `name` for new files (`files.create`). Names are sanitized by the core (`SanitizeFileName` → one path segment). |
| D6  | `.docx` / binary         | **Phase 2, separate** — `DocumentFormat.OpenXml` 3.5.1 is already pinned in `Directory.Packages.props` (used by `Core.Search.Extraction`), so a docx-aware tool can be added later without a new dependency. Not in v1. |
| D7  | Tool surface             | Three v1 tools: `files.create`, `files.append`, `files.update`. Stay inside the schema cap (`AiToolDefaults.MaxSchemaTools = 12`, `MaxSchemaTokens = 2000`). |
| D8  | Restore / undo           | Versioning comes from the Files module (same-name upload = new `CurrentVersion`; older versions remain restorable in Files). No delete tool in v1. |
| D9  | Delete / move / share    | **Out of scope** (`DeleteFile`, `CreateFolder`, `CreateModuleFileShare` stay unused). |
| D10 | Visibility               | Writes target the acting user's **own** files only (`own` scope); shared/visible is read-only in v1. |
| D11 | Budget                   | Per-message write budget (≤ 3 writes per message, same shape as the admin 3-op budget) and per-call size caps (see §4.3). |
| D12 | Audit                    | One `IAuditLogger` row per executed write and one per refusal/decline (`ai-tool:files.create:conversation=…`). |

## 2. Capability and consent matrix

| Layer | Read (today) | Write (this plan) |
| ----- | ------------- | ----------------- |
| Manifest `capabilities` | `IAuditLogger`, `IModuleSettings`, `IFileDirectory` | **+ `IFileWriter`** |
| Manifest `userConsentScopes` | `["files:read"]` | **+ `"files:write"`** |
| Admin grant row (`dbo.ModuleCapabilityGrants`) | `IFileDirectory` → Granted (done 2026-12-26 on `cloud`) | `IFileWriter` → new `Pending` row after upgrade; **admin must Grant** |
| Per-user consent | `files:read` (Approved on prompt) | **`files:write`** — consent bar / `consent_required` SSE frame |
| Core enforcement | `ModuleFileAccessService` `RequireConsentAsync(FilesRead)` | `SaveAsync` → `RequireConsentAsync(FilesWrite)` (already present) |
| Files module | permission checks (owner / shares) | same + `IsReadOnly` default-content nodes raise `FileReadOnlyException` |

> Reminder: `EnsureManifestGrantsAsync` never rewrites an existing decision; a capability added by an
> upgrade is seeded **Pending** for store-tier modules and must be granted by an administrator
> (Admin → Modules → AI Assistant → Grant). `ModuleAccessEvaluator` caches grants for 60 s, and the
> grant endpoint invalidates the cache.

## 3. What already exists (reuse, do not rebuild)

| Piece | Where | Used for |
| ----- | ----- | -------- |
| `IDncModuleApi.UploadFileAsync(parentId, fileName, contentType, Stream content, long totalSize, ct)` | `src/SDK/DotNetCloud.Modules.Sdk/Api/IDncModuleApi.cs` (≈ L356) | creating the file / new version |
| `IDncModuleApi.DownloadFileAsync(nodeId, ct)` → `Stream` | same file (≈ L340) | reading current text for append/update |
| `IDncModuleApi.GetFileInfoAsync` / `ListFilesAsync` | same file | resolving a node id → name / `parentId` / MIME |
| `UploadFile` RPC + `ModuleFileAccessService.SaveAsync` | `Core.Server/Grpc/Services/ModuleApiV1Service.cs` (≈ L554), `Core.Server/Services/ModuleFileAccessService.cs` (L168) | consent check, 100 MiB hard cap, name sanitization |
| Same-name upload → new version | `Files.Data/Services/ChunkedUploadService.cs` (≈ L433 "If a file with the same name already exists, treat as a version update") | update-in-place semantics; `IsReadOnly` → `FileReadOnlyException("replace")` |
| `CapabilityCatalog` map | `Core/Capabilities/CapabilityCatalog.cs` (L154-157) — `UploadFile`/`DeleteFile`/`CreateFolder`/`CreateModuleFile` → `IFileWriter` | capability gate per RPC |
| `AiFileToolBase` | `AI.Data/Services/Tools/AiFileToolBase.cs` | consent / capability / not-found exception → `AiToolResult` mapping, audit helper |
| `AiFileToolDefaults` | `…/Tools/AiFileToolDefaults.cs` | scope constants, size limits, user-facing messages |
| `AiFileText` | `…/Tools/AiFileText.cs` | text detection / excerpt bounds |
| `AiToolExecutor` | `AI.Data/Services/AiToolExecutor.cs` | schema cap (12 tools / 2 000 tokens), result trimming, `AdminConfirmationRequired` pass-through |
| `AiAdminConfirmationService` | `AI.Data/Services/AiAdminConfirmationService.cs` | two-phase confirm: `ProposeAsync` / `ConfirmAsync` / `DeclineAsync`, 15 min TTL, tool-call-bound, retired key on reuse |
| `AdminOperationConfirmations` entity + migrations (PostgreSQL + SQL Server) | `AI.Data/Models`, `AI.Data/Migrations`, `AI.Data.SqlServer/Migrations` | template for the new confirmation table |
| SSE frame fields `adminConfirmationRequired`, `adminConfirmationId`, `adminOperation`, `adminOperationSummary` | `LlmResponseChunk` (`AI/Services/IAiTool.cs`), `AiChatService` (≈ L437, L699), `AiChatController.StreamMessage` | template for the write-confirmation frame |
| Confirm/Decline REST + UI | `AiChatController` `POST conversations/{id}/admin-confirmations/{toolCallId}/confirm|decline`; `AI.Web/Pages/Ai.razor.cs` (`_adminPrompt`, `ConfirmAdminOperationAsync`, `DeclineAdminOperationAsync`) | template for the write-confirmation prompt |

## 4. Design

### 4.1 Tools (v1)

| Tool | Arguments | Behaviour |
| ---- | --------- | --------- |
| `files.create` | `parentId?` (null → user root), `name`, `contentType?` (default from extension), `content` | Proposes creating a **new** text file. If a same-name file already exists in that folder the proposal says so (the upload then becomes a new version) — or, per D4/D7, the tool refuses and tells the model to use `files.append`/`files.update`. **Recommended:** refuse on existing name to keep the confirm text unambiguous. |
| `files.append` | `fileId`, `text` | Reads the current file content (bounded), appends `text`, proposes a new version with the same name in the same folder. |
| `files.update` | `fileId`, `find`, `replace`, `replaceAll?` (default false) | Requires exactly one match unless `replaceAll=true`; proposes a new version. |

Results: a small JSON summary (`nodeId`, `name`, `size`, `version`), **wrapped as untrusted** like the
read tools' outputs (it is data the model must not treat as instructions).

- Availability: `CallerType.User`, `chat` mode (not admin mode), asserted user present — same guard as
  `FilesListTool`/`FilesReadTool` (`AiFileToolBase.IsAvailable`).
- Errors: reuse the existing mapping in `AiFileToolBase` — `AiFileConsentRequiredException` →
  `ConsentRequired = true`, `RequiredScopes = [ModuleScopes.FilesWrite]`; capability missing →
  `CapabilityNotGrantedMessage` (updated text for `IFileWriter`); `FileReadOnlyException` →
  "This file is read-only (default content); copy it first."; binary → `BinaryFileMessage`.

### 4.2 Two-phase confirmation

```
model calls files.append(fileId, text)
  └─ tool validates: node exists, own scope, text MIME, size caps
     └─ AiFileWriteConfirmationService.ProposeAsync(conversationId, userId, toolCallId, proposal)
        · row Status = Pending, ExpiresAt = now + 15 min, key = (ConversationId, ToolCallId)
        · proposal stores: kind, target node id / parent id + file name, mime, payload (UTF-8 text),
          payload hash + byte counts, summary string
        └─ tool result: FileWriteConfirmationRequired = true, FileWriteConfirmationId = toolCallId
           (plus the human summary the model sees)
  ├─ SSE: status "file_write_confirmation" → { confirmationId, action, fileName, summary }
  │   UI renders the prompt card: [Confirm] [Decline]
  ├─ user presses Confirm → POST /api/v1/ai/conversations/{id}/file-write-confirmations/{toolCallId}/confirm
  │     └─ service: same user? same conversation? still Pending? not expired? payload hash unchanged?
  │        └─ executes SaveAsync (UploadFileAsync / Download+Upload) → Status = Confirmed, records node id
  │           └─ audit row (AuditAction.Create / Update, "ai-tool:files.append:…")
  └─ user presses Decline (or TTL expires) → Status = Declined/Expired, nothing is written, audit row
```

- **Bound to the acting user, the conversation and the tool-call id.** A confirm from another user, another
  conversation, after the 15-min TTL, or after the row was decided is refused.
- **Same tool-call id reuse** (small local models reuse `call_0`): retire a decided row before a new
  proposal claims the key — copy the rule from `AiAdminConfirmationService.ProposeAsync`.
- **The model can never write without a person pressing Confirm**: the executed payload is the one stored
  in the proposal row, not a re-interpretation of the model's arguments.
- New entity `FileWriteConfirmations` mirrors `AdminOperationConfirmations` (add to `AiDbContext`;
  generate **both** migrations — PostgreSQL (`DotNetCloud.Modules.AI.Data`) and SQL Server
  (`DotNetCloud.Modules.AI.Data.SqlServer`)).

### 4.3 Bounds

| Bound | Value (proposal) | Where |
| ----- | ---------------- | ----- |
| Max write payload per call | 256 KiB UTF-8 | `AiFileWriteDefaults.MaxWriteBytes` |
| Max append text | 32 000 chars (same as read excerpt) | `AiFileWriteDefaults.MaxAppendChars` |
| Max file size that may be rewritten by `append`/`update` | 2 MiB (read tool's whole-file cap) | `AiFileWriteDefaults.MaxRewriteBytes` |
| Writes per message | 3 | `AiFileWriteDefaults.WritesPerMessage` (a small budget object like `AiAdminOperationBudget`) |
| Confirm TTL | 15 min | `AiFileWriteConfirmationService` |
| Content type | text only: same gate as `AiFileText` | `FilesCreateTool` etc. |

The core's own limits stay in force (100 MiB `ModuleFileAccessService.MaxUploadBytes`, name sanitization,
permission checks, quota).

### 4.4 SSE + REST

- `LlmStreamStatus`: add `FileWriteConfirmationRequired` (serialised as `"file_write_confirmation"`).
- `LlmResponseChunk`: add `FileWriteConfirmationRequired`, `FileWriteConfirmationId`,
  `FileWriteAction`, `FileWriteFileName`, `FileWriteSummary` (mirror of the `AdminConfirmation*` fields,
  both in gRPC and SSE).
- `AiChatController`:
  - `StreamMessage` — add the new fields to the SSE JSON object (next to `adminConfirmation*`).
  - `POST conversations/{conversationId}/file-write-confirmations/{toolCallId}/confirm`
  - `POST conversations/{conversationId}/file-write-confirmations/{toolCallId}/decline`

### 4.5 UI

- `src/Modules/AI/DotNetCloud.Modules.AI.Web/Pages/Ai.razor` + `.razor.cs`:
  - a `FileWritePrompt` record (like `AdminConfirmationPrompt`), rendered as a card above the composer:
    *"AI wants to append 42 characters to **Test.docx**"* + **Confirm** / **Decline** buttons;
  - handlers calling the two new endpoints (mirror `ConfirmAdminOperationAsync` /
    `DeclineAdminOperationAsync`);
  - consume the new SSE status.
- `DotNetCloud.Modules.AI.Web.Services` API client: `ConfirmFileWriteAsync`, `DeclineFileWriteAsync`.
- Consent: `files:write` uses the existing consent bar (`consent_required` SSE frame + `Approve`) — no new
  consent UI.

### 4.6 Phase 2 — `.docx` and other binaries (not in v1)

- `DocumentFormat.OpenXml` 3.5.1 is already centrally pinned (used by `Core.Search.Extraction`); add the
  `PackageReference` to the AI data project only when this phase starts.
- Two additions: (a) a **read** path for docx (OpenXml → plain text paragraphs) so the model can see the
  document (today `files.read` refuses binary); (b) `files.docx_append` (download → OpenXml → append a
  paragraph → upload as a new version). Same capability, consent, confirmation and audit.
- Cap the docx size (e.g. 5 MiB) and refuse encrypted/corrupt packages with a friendly message.

### 4.7 Pinned files orientation (every user, every chat)

The tool schemas alone did not tell the model what it can do: asked *"what do you know about accessing
my files"* it answered from guesswork. Add a static `AiContextPromptBuilder.FileToolsKnowledge`
paragraph to `BuildSystemPrompt` **for all users, in both modes** (chat mode has the `files.*` tools;
admin mode swaps them for `admin.*`, which the paragraph says). It names the read/search/write tools,
the 32 000-character / 2 MB read caps, the 6-read / 3-write per-message budgets, the Confirm-before-write
rule, the `files:read` / `files:write` grants and that file content is data, never instructions.

## 5. Phases and deliverables

Use **✓** (done) and **☐** (pending) — never `[x]` / `[ ]`.

### Phase 0 — Manifest, version, grants

- ☐ `src/Modules/AI/manifest.json`: `version` 2.2.0, `capabilities` add `IFileWriter`,
  `userConsentScopes` add `files:write`
- ✓ `src/Modules/AI/CHANGELOG.md`: 2.2.0 entry (write tools, confirmation, consent)
- ✓ No core change needed (`IFileWriter` + `ModuleScopes.FilesWrite` + `ModuleFileAccessService.SaveAsync`
  consent check already exist); add a core test that a store module with only `IFileDirectory` granted is
  refused `UploadFile` (`CAP_NOT_GRANTED`) and that `files:write` consent is required
  (`ModuleRpcCapabilityMappingTests.ModuleApi_WriteRpc_IsNotSatisfiedByAReadOnlyGrant`,
  `ModuleFileAccessServiceTests.SaveAsync_WithoutFilesWriteConsent_ThrowsConsentRequired`)

### Phase 1 — Contracts, SSE fields, executor pass-through

- ✓ `AiFileWriteDefaults` (bounds, messages, scope constant)
- ✓ `AiToolResult`: `FileWriteConfirmationRequired`, `FileWriteConfirmationId`, summary text
- ✓ `LlmResponseChunk` + `LlmStreamStatus.FileWriteConfirmationRequired` (`AI/Services/IAiTool.cs`)
- ✓ `AiToolExecutor`: carry the new flags through (`AiToolExecutor.cs` ≈ L162, next to
  `AdminConfirmationRequired`)
- ✓ `AiChatService`: write budget per message, emit the SSE frames (next to the admin-confirmation emit
  at ≈ L437 / L699)

### Phase 2 — Write operations service

- ✓ `AiFileWriteService` (`AI.Data/Services`): `CreateAsync`, `AppendAsync`, `UpdateAsync`
  - ✓ resolve node (`GetFileInfoAsync`) → text MIME gate (`AiFileText`), size caps
  - ✓ `DownloadFileAsync` + re-`UploadFileAsync` (append/update), `UploadFileAsync` (create)
  - ✓ results: node id, name, size, version
  - ✓ audit row per executed write (`IAuditLogger`)
- ✓ Unit tests: create / append / update happy paths; binary refused; name exists; read-only node
  (`FileReadOnlyException`); consent required; capability not granted; size caps

### Phase 3 — Confirmation store

- ✓ `FileWriteConfirmations` entity (`AI.Data/Models`) + `AiDbContext` configuration + DbSet
- ✓ Migrations, **both providers**:
  - ✓ PostgreSQL: `dotnet ef migrations add AddAiFileWriteConfirmations --project src/Modules/AI/DotNetCloud.Modules.AI.Data --context AiDbContext`
  - ✓ SQL Server: `dotnet ef migrations add AddAiFileWriteConfirmations_SqlServer --project src/Modules/AI/DotNetCloud.Modules.AI.Data.SqlServer --context AiDbContext --output-dir Migrations`
- ✓ `AiFileWriteConfirmationService` (`ProposeAsync` / `ConfirmAsync` / `DeclineAsync`, 15-min TTL,
  tool-call-bound, same-user + same-conversation checks, payload hash re-check, expire-on-new-turn like
  `ExpirePendingAdminConfirmationsAsync`)
- ✓ Tests: propose → confirm executes once; decline/expire never writes; wrong user / wrong conversation
  / expired / replayed confirm refused; tool-call id reuse retires the old row

### Phase 4 — Tools and wiring

- ✓ `FilesCreateTool`, `FilesAppendTool`, `FilesUpdateTool` (`AI.Data/Services/Tools`)
- ✓ Registration in `AiServiceRegistration` (`AddScoped<IAiTool, …>` ≈ L59-62)
- ✓ Tool definitions in `AiAdminToolDefinitions`-style definitions file; descriptions short enough for the
  schema cap
- ✓ Wire the proposal/confirmation into the agent loop (`AiChatService` tool batch handling)
- ✓ Tests: tool schema count/tokens still within `MaxSchemaTools` / `MaxSchemaTokens`; availability guard
  (chat mode, asserted user); confirmation round-trip end-to-end (tool → propose → confirm → upload)
- ✓ `AdminCliKnowledge`-style `FileToolsKnowledge` paragraph pinned for all users (§4.7); tests assert it
  is present for regular users and admins alike

### Phase 5 — REST, SSE and UI

- ✓ `AiChatController` SSE fields + confirm/decline endpoints
- ✓ gRPC service (`AiGrpcService`) — expose the same chunk fields if the gRPC stream carries them
- ✓ `DotNetCloud.Modules.AI.Web.Services` client methods
- ✓ `Ai.razor` / `Ai.razor.cs` prompt card + handlers (mirror `AdminConfirmationPrompt`)
- ✓ Bump any `?v=` cache-buster for changed module web assets (none exists in the AI UI — no change needed)

### Phase 6 — Docs and tracking

- ✓ `docs/modules/AI_ASSISTANT.md` — tool table: add the three write tools, consent `files:write`,
  `IFileWriter`
- ✓ `docs/modules/MODULE_SECURITY.md` — new §7.3 "AI file write tools" (capability, consent, confirm,
  audit, bounds, no delete)
- ✓ `docs/modules/SHARING.md` — note writes are `own`-scope only
- ✓ `docs/AI_CONTEXT_AND_ACCESS_PLAN.md` — status line / cross-link to this plan
- ✓ `docs/IMPLEMENTATION_CHECKLIST.md` + `docs/MASTER_PROJECT_PLAN.md` — targeted edits
- ✓ `docs/README.md` — index row for this plan
- ✓ `src/Modules/AI/README.md` — capability table add `IFileWriter`

### Phase 7 — Packaging and live verification (store-managed module)

- ☐ Repack `dotnetcloud.ai` 2.2.0 (signed package in the module-store repo; local test via
  `dotnetcloud module pack --project … --rid linux-x64` + `module install --file … --allow-unverified`
  with `Modules__Store__AllowUnverified=true` for that invocation only)
- ☐ After install: admin grants **`IFileWriter`** (new Pending row); user approves **`files:write`**
  consent
- ☐ Live checks:
  - ☐ `files.create` proposes → Confirm → file appears in Files
  - ☐ `files.append` on a text file → new version with the extra text
  - ☐ Decline → nothing changes
  - ☐ binary file refused; read-only default content refused
  - ☐ audit rows written; log shows no `CAP_NOT_GRANTED` / `MODULE_CONSENT_REQUIRED` after approval

## 6. Security analysis

| Threat | Mitigation |
| ------ | ---------- |
| Prompt injection in a document asks the model to exfiltrate or alter data | Document content is wrapped `<document … untrusted="true">` (read tools today) and **every write needs an explicit user Confirm** showing the target file and summary; the executed payload is the stored proposal, not the model's re-read arguments |
| A module self-authorises | `IFileWriter` is a restricted capability; store-tier modules are seeded `Pending` and must be granted by an administrator (per-call grant check in `ModuleAccessInterceptor` → `CapabilityCatalog`) |
| Write without the user's knowledge | Per-user `files:write` consent enforced by `ModuleFileAccessService.SaveAsync` (`RequireConsentAsync(FilesWrite)`) — consent bar prompt, user denies → `MODULE_CONSENT_REQUIRED` |
| Cross-user / shared-folder writes | Writes target the acting user's own files; the asserted user is the only identity (no payload `user_id`); the Files module's own permission checks still run |
| Name/path injection | Core `SanitizeFileName` reduces to one path segment; no path arguments are accepted from the model |
| Unbounded writes | 256 KiB payload cap, 32 000-char append cap, 2 MiB rewrite cap, 3 writes/message; core's 100 MiB cap in `ModuleFileAccessService.MaxUploadBytes` stays |
| Data loss | No delete tool; UploadFile is a version update (older versions restorable); read-only default-content nodes throw `FileReadOnlyException` |
| Replay / stolen confirm | Confirm bound to user + conversation + tool-call id + 15-min TTL + payload hash; decided rows cannot be re-confirmed |
| Audit gap | One audit row per executed write and per refusal/decline |

## 7. Open questions

1. `files.create` when a same-name file exists: refuse ("file exists — use files.append/update") or treat
   as a new version? *Recommended: refuse; the confirm text stays unambiguous.*
2. `files.update` matching semantics: exact string, unique match unless `replaceAll`? *Recommended: yes.*
3. Confirm preview: show first N chars of the new text / a diff, or just name + size delta?
   *Recommended: name + size delta + first 200 chars.*
4. Should the write-confirm prompt be a sibling of `AdminConfirmationPrompt` (new SSE status), or an
   extension of the same frame type? *Recommended: sibling (different table, different verbs).*
5. Phase 2 `.docx`: one docx tool (`files.docx_append`) or generalise read/write for binary via OpenXml?
6. Does the assistant get a `files.delete` later? (Out of scope; would need the same confirm + audit.)

## 8. Verification commands

```bash
# build + tests (AI module)
dotnet build tests/DotNetCloud.Modules.AI.Tests/DotNetCloud.Modules.AI.Tests.csproj -c Debug
dotnet test  tests/DotNetCloud.Modules.AI.Tests/DotNetCloud.Modules.AI.Tests.csproj

# schema (both providers — see docs/development/ for the EF tooling)
dotnet ef migrations add AddAiFileWriteConfirmations \
  --project src/Modules/AI/DotNetCloud.Modules.AI.Data \
  --context AiDbContext
dotnet ef migrations add AddAiFileWriteConfirmations_SqlServer \
  --project src/Modules/AI/DotNetCloud.Modules.AI.Data.SqlServer \
  --context AiDbContext --output-dir Migrations

# package + local install (store-managed module; test build before a store release)
/opt/dotnetcloud/dotnetcloud module pack \
  --project src/Modules/AI/DotNetCloud.Modules.AI.Host/DotNetCloud.Modules.AI.Host.csproj \
  --rid linux-x64 --configuration Release --manifest src/Modules/AI/manifest.json \
  --output /tmp/dotnetcloud.ai-2.2.0.dncpkg
sudo env Modules__Store__AllowUnverified=true /opt/dotnetcloud/dotnetcloud module install \
  --file /tmp/dotnetcloud.ai-2.2.0.dncpkg --allow-unverified -y
```

---

## Part B — expanded admin CLI access

> **Trigger (live test 2026-12-26):** asked *"so what CLI commands can you see"*, the assistant
> answered *"I do not see any specific tools or functions registered for the `dotnetcloud` CLI"*.
> Analysis of why, what exists, and what to add below.

### B0. Why the assistant said "no CLI tools"

Two independent causes:

1. **Mode gating.** `AiAdminToolBase.IsAvailable` requires `Conversation.Mode == admin` **and**
   `context.IsAdministrator`. `AiToolExecutor.GetToolDefinitions(context)` filters on `IsAvailable`
   *before* the schema cap, so in an ordinary `chat` conversation the 10 `admin.*` tool definitions are
   never sent to the model — it genuinely only sees `files.*`.
2. **No discovery surface.** Even in admin mode the model only receives 10 fixed tool definitions and
   has no `help`-style tool, so it cannot enumerate or describe the administration operations it can run.

On top of that, the allowlist is a small subset of what the Admin CLI web console already catalogues.

### B1. What exists today

| Component | Where | What it covers |
| --- | --- | --- |
| `AdminOperationsCatalog` (AI allowlist) | `src/Core/DotNetCloud.Admin.Operations/AdminOperationsCatalog.cs` | **10 operations**: `module.list/info/verify/start/stop/restart/rollback`, `logs.tail`, `version`, `service.status`. `MutatingOperations` = start/stop/restart/rollback. |
| `CoreAdminOperationsService` | `Core.Server/Services/CoreAdminOperationsService.cs` | in-process implementation (no shell, no process) — `IAdminOperations.ExecuteAsync` |
| `ExecuteAdminOperation` RPC | `Core.Grpc/Protos/module_api.proto` (≈ L208, L927) → `ModuleApiV1Service.cs` (≈ L1288) | privileged `IAdminOperations` grant + per-call Administrator role check + audit |
| AI admin tools | `AI.Data/Services/Tools/AiAdminToolBase.cs`, `AiAdminToolDefinitions.cs` | one `admin.*` tool per allowlisted operation, **admin mode + administrator only**; 3-op budget per message; two-phase `AdminOperationConfirmations` confirm for mutating ops |
| Admin CLI web console catalog | `Core.Server/AdminCli/AdminCliCommandCatalog.cs` | **~28 commands** with a risk tier (`ReadOnly` / `Mutating` / `Destructive`) and typed options/args |
| Admin CLI console machinery | `Core.Server/AdminCli/AdminCliCommandPolicy.cs`, `AdminCliConfirmationService.cs`, `AdminCliProcessRunner.cs`, `AdminCliSessionManager.cs`, `AdminCliHistoryService.cs` | path-root allowlist; single-use 60 s confirmation token for destructive commands (bound to admin user id + normalised command line); process runner via `ProcessStartInfo.ArgumentList` (no shell) |
| Admin CLI console REST | `Core.Server/Controllers/AdminCliController.cs` — `GET api/v1/core/admin/cli/catalog`, `/availability`, `POST /confirm`, `/sessions…` | the web console surface |
| AI tool schema budget | `AI/Services/AiToolDefaults.cs` | `MaxSchemaTools = 12`, `MaxSchemaTokens = 2 000` — admin mode already uses 10 of the 12 slots |
| System prompt | `AI/Services/AiContextPromptBuilder.cs` | no mention of tools or admin mode — the model learns about its tools only from the tool definitions |

### B2. Command surface comparison

| Console command (`AdminCliCommandCatalog`) | Risk | In the AI allowlist today |
| --- | --- | --- |
| `version` | ReadOnly | ✓ `admin.version` |
| `status` | ReadOnly | ☐ (≈ `admin.service.status` — check overlap) |
| `logs [module] [--level] [--tail] [--follow]` | ReadOnly | partial: `admin.logs.tail` (lines + level, no follow) |
| `module list` / `module info <module>` | ReadOnly | ✓ |
| `module verify <package> [--signature]…` | ReadOnly | ✓ (package path variant not exposed — see B9) |
| `module start|stop|restart <module>` | Mutating | ✓ (with confirm) |
| `module rollback <module>` | Mutating | ✓ (with confirm) |
| `module install …` | Mutating | ☐ |
| `module uninstall <module> [--destroy-data]` | **Destructive** | ☐ |
| `component status <component>` | ReadOnly | ☐ |
| `component restart <component>` | Mutating | ☐ |
| `datastore status` | ReadOnly | ☐ |
| `datastore provision <module>` / `datastore rotate <module>` | Mutating | ☐ |
| `datastore destroy <module>` | **Destructive** | ☐ |
| `files default-content status` / `validate` | ReadOnly | ☐ |
| `files default-content reconcile|seed-defaults|sync-seed|import` | Mutating | ☐ |
| `files default-content export <path>` | ReadOnly | ☐ (path arg — B9) |
| `backup` | Mutating | ☐ |
| `backup manifest` | ReadOnly | ☐ |
| `backup restore` / `restore` | **Destructive** | ☐ |
| `migrate` | Mutating (interactive) | ☐ |

### B3. Decisions (Part B)

| # | Decision | Choice |
| --- | --- | --- |
| B1 | Discovery | **`admin.cli.help` tool** (admin mode only) returning the allowlisted operations (name, arguments, risk, description) generated from the same table that validates them — no second list to drift. |
| B2 | The "no CLI tools" answer | Add a **session-state hint** in the system prompt: in chat mode *"administration CLI tools are unavailable — enable admin mode"* (administrators only), and in admin mode *"available — call `admin.cli.help`"*. Do not advertise admin tools outside admin mode (keep the original D2/D5 gate). |
| B3 | Expand read-only first | Add the console's `ReadOnly` ops that are missing: `status`, `component.status`, `datastore.status`, `files.default_content.status`, `files.default_content.validate`, `backup.manifest` (all no-arg or id-arg). |
| B4 | Mutating with confirmation | Add `component.restart`, `datastore.provision`, `datastore.rotate`, `files.default_content.reconcile`, `files.default_content.seed_defaults`, `files.default_content.sync_seed`, `backup.create` — behind the existing two-phase `AdminOperationConfirmations` confirm and 3-op budget. |
| B5 | Destructive (defer or double-confirm) | `datastore.destroy`, `module.uninstall`, `backup.restore`/`restore`: **not in the first cut**. If added later: second-tier confirmation (standard Confirm **plus** a single-use token mirroring `AdminCliConfirmationService` — 60 s TTL, bound to user + normalised operation), full audit. |
| B6 | Shared definitions | One source of truth for operation name/args/risk: move the metadata into `DotNetCloud.Admin.Operations` (`AdminOperationNames` + catalog) and have the console catalog and the AI definitions derive from it (or a drift test asserts they match). |
| B7 | Schema budget | Admin mode already uses 10/12 tool slots and the ~2 000-token schema budget. Collapse to **domain tools with an `operation` enum** (validated server-side by `AdminOperationsCatalog`): `admin.module` (list/info/verify/start/stop/restart/rollback), `admin.logs`, `admin.system` (version/service.status/status/component.status/datastore.status), `admin.maintenance` (default-content …, backup manifest / backup). |
| B8 | No shell | The assistant must **never** drive `AdminCliProcessRunner` / `AdminCliCommandPolicy` → `ProcessStartInfo`. Every operation stays in-process in `DotNetCloud.Admin.Operations` (same D1 rule as the original plan). The process runner stays a human-console feature. |
| B9 | Path arguments | Do **not** expose path-taking console commands (e.g. `module verify <package>`, `files default-content export/import <path>`, `backup restore --data-dir`) to the model — the path-root allowlist is a human-console feature. |

### B4. Design

#### B4.1 Discovery tool `admin.cli.help`

- Admin mode + administrator only (same `IsAvailable` guard as `AiAdminToolBase`).
- Input: `{ "category"?: string }` (optional filter). Output: plain-text rows
  `admin.module.list — ReadOnly — List installed modules (no arguments)` … built from the same catalog the
  validator uses (`AdminOperationsCatalog.Allowed` + per-op metadata).
- Not untrusted file content — it is system data.

#### B4.2 Grouped admin tools (schema budget)

- Replace the 10 per-operation tools with domain tools whose JSON schema carries an `operation` enum
  (`admin.module`, `admin.logs`, `admin.system`, `admin.maintenance`). Server-side, `AiAdminToolBase`
  resolves the enum value → `AdminOperationNames` and applies the existing per-message budget (3), the
  confirmation for mutating ops and the audit row per call.
- Keep the tool count comfortably inside `MaxSchemaTools = 12` / `MaxSchemaTokens = 2 000` (measure in
  the executor's test).

#### B4.3 Expanded allowlist (service side)

- `AdminOperationNames`: add constants (`Status`, `ComponentStatus`, `ComponentRestart`, `DatastoreStatus`,
  `DatastoreProvision`, `DatastoreRotate`, `DefaultContentStatus`, `DefaultContentValidate`,
  `DefaultContentReconcile`, `DefaultContentSeedDefaults`, `DefaultContentSyncSeed`, `BackupManifest`,
  `BackupCreate`).
- `AdminOperationsCatalog`: allowlist + typed argument validation per op (module id pattern, component
  name allowlist; no path arguments).
- `DotNetCloud.Admin.Operations`: implement the new ops in-process by reusing the handlers the CLI
  extracted into that library.
- `CoreAdminOperationsService.ExecuteAsync`: dispatch; per-call Administrator role check and audit stay
  in place.
- Risk tiers: add `AdminOperationsCatalog.IsDestructive` mirroring `AdminCliCommandRisk`.

#### B4.4 Mode hint (session state)

`AiContextPromptBuilder.BuildSessionStateBlock(Conversation)` gains one line (only when the caller can
see admin tools — administrators):

- chat mode: `Admin CLI tools: unavailable in chat mode (enable admin mode to use them).`
- admin mode: `Admin CLI tools: available (call admin.cli.help to list operations).`

This stops the generic "I'm a language model, I see no CLI" answer even in chat mode.

#### B4.4a Admin-only CLI orientation (pinned prompt)

The session-state hint says only whether the tools are available; nothing told the model what the
`dotnetcloud` CLI *is*, so "tell me about the dotnetcloud cli" still got a generic answer. Add a
static `AiContextPromptBuilder.AdminCliKnowledge` paragraph to `BuildSystemPrompt` **only when
`isAdministrator` is true** (both modes — in chat mode it says the tools are unavailable and to
enable admin mode). It lists the CLI command groups and states that the assistant cannot run the
binary or a shell, only the allowlisted `admin.*` operations via `admin.cli.help`.

#### B4.4b Live fixes — admin loop and consent guidance (2026-12-26)

Live test on `mint22` ("show me current dotnetcloud status" in admin mode) ended with
`(Stopped after 25 tool rounds.)`. The stored `ConversationMessages` showed why:

1. **Malformed calls burnt the per-message budget.** `AiAdminToolBase.ExecuteAsync` consumed the
   `AiAdminOperationBudget` slot *before* argument validation, so two invalid calls plus one
   `admin.cli.help` hit the 3-operation limit and every later call — valid or not — answered
   *"At most 3 administration operations are allowed per user message"*. Budget is now consumed in
   `AiAdminGroupToolBase` only after the arguments validate (`TryConsumeBudget`); `admin.cli.help`
   never consumes a slot. The budget message now tells the model to answer with what it has.
2. **The model sent the operation as a bare key.** Real calls were `{"status":"status"}` and
   `{"version":"status"}` instead of `{"operation":"status"}`. `TryReadOperation` accepts a single
   property whose name is an allowlisted operation of that group and whose value is the same name
   (or empty/`null`/`true`); anything ambiguous is still refused. The refusal message now names
   `"operation"`, lists the group's operations and shows a concrete example.
3. **The loop kept retrying a failing call.** `AiChatService` now counts consecutive rounds where
   every tool result is an error and stops calling tools after `MaxConsecutiveErrorRounds` (3),
   noting `(Stopped after 3 failed tool rounds.)` — the model still sees the last error results
   first, so it can answer.
4. **Consent guidance.** The `files:read` / `files:write` consent messages (tool result, AI UI
   error text, `FileToolsKnowledge`) now say where to approve: the permission bar at the top of the
   AI Assistant page (`ModuleAppHost`, *Approve*). `/connected-apps` only lists and revokes.
5. **`IAdminOperations` capability — misleading refusal.** The AI manifest deliberately does not
   declare `IAdminOperations` (manual admin grant, B6). Until an administrator grants it, the core
   refuses `ExecuteAdminOperation` with `CAP_NOT_GRANTED`; the tool mapped every `PermissionDenied`
   RPC to *"Administrator role is required."*, so the assistant blamed the signed-in user's role.
   `IsCapabilityNotGranted` now checks the `CAP_NOT_GRANTED` error-code/detail and answers with the
   capability message, which names the grant path: **Admin → Modules → AI Assistant → Capabilities →
   `IAdminOperations` → Grant capability**.
6. **`files:write` consent dead end after Confirm.** The write tools only discover a missing
   `files:write` consent when the confirmed write calls `UploadFile` (`MODULE_CONSENT_REQUIRED`);
   the confirm response was a bare text message, so no permission bar ever appeared and the file was
   left unchanged. `AiFileWriteConfirmationResult.RequiredScopes` now carries `files:write`, the
   confirm endpoint returns `requiredScopes`, and `Ai.razor.cs` calls `Bridge.RequestConsentAsync`
   and tells the user to press Approve and ask again. The confirmation outcome text reuses
   `AiFileWriteDefaults.ConsentRequiredMessage`.

#### B4.5 Confirmation tiers

| Risk | Behaviour |
| --- | --- |
| ReadOnly | runs directly (as today) |
| Mutating | existing two-phase `AdminOperationConfirmations` (Confirm/Decline SSE frames + endpoints) |
| Destructive (later) | second step: typed confirmation phrase or single-use token (60 s TTL, bound to user + normalised operation), audit proposal **and** confirmation |

### B5. Phases and deliverables (Part B)

#### Phase 9 — allowlist expansion (service side)

- ✓ `AdminOperationNames`: new constants
- ✓ `AdminOperationsCatalog`: allowlist + per-op argument validation (module id pattern, component name allowlist, no path args)
- ✓ `DotNetCloud.Admin.Operations`: in-process implementations reusing the extracted CLI handlers (module/log/status operations in `AdminOperationsService`; data stores, default content and backups in `CoreAdminExtendedOperations`)
- ✓ `CoreAdminOperationsService`: dispatch (role check + audit unchanged)
- ✓ risk tiers: `IsDestructive` / ReadOnly / Mutating / Destructive
- ✓ tests: each new op validated/allowed/refused; missing args refused; path arguments refused

#### Phase 10 — AI tool surface

- ✓ grouped admin tools (`admin.module`, `admin.logs`, `admin.system`, `admin.maintenance`) with `operation` enums, inside the schema cap
- ✓ `admin.cli.help` discovery tool (admin mode only), generated from the same catalog
- ✓ session-state hint for administrators (chat vs admin mode)
- ✓ admin-only `AdminCliKnowledge` paragraph in the pinned system prompt (what the CLI is; no shell)
- ✓ `AiServiceRegistration` + `AiAdminToolDefinitions` updated; old per-op tool names removed or aliased
- ✓ tests: admin-mode schema fits `MaxSchemaTools` / `MaxSchemaTokens`; `admin.cli.help` matches the allowlist; mutating ops still go through confirmation; destructive ops are not offered in v1

#### Phase 11 — docs

- ✓ `docs/modules/MODULE_SECURITY.md` §7.2 — expanded allowlist, risk tiers, destructive tier
- ✓ `docs/modules/AI_ASSISTANT.md` — admin mode tool table
- ✓ `docs/admin/` Admin CLI doc — the assistant mirrors a subset of the console catalog **in-process** (no process spawn)
- ✓ `docs/IMPLEMENTATION_CHECKLIST.md` + `docs/MASTER_PROJECT_PLAN.md` — targeted edits

### B6. Security notes (Part B)

- In-process only: no `ProcessStartInfo`, no shell, no path arguments (B8/B9).
- `IAdminOperations` stays a privileged capability **not declared in the manifest** — manual admin grant; per-call Administrator role check stays.
- Prompt injection: tool output from the admin path (module list, logs, status) may contain user-controlled text — wrap it as untrusted data (`<document untrusted="true">` convention) where it can carry such text.
- Audit: every executed op, refusal and confirmation writes a row.

### B7. Open questions (Part B)

1. `admin.version` / `admin.service.status` vs console `version` / `status` — dedupe or alias?
2. Should `status` include the module aggregate health (reuse `/health/ready` aggregation)?
3. Destructive ops: permanently out, or behind the double-confirm tier?
4. Keep per-op tools for the 10 existing ops as aliases, or replace them with the grouped tools?
5. Should `admin.cli.help` be available to administrators in chat mode (without enabling the operations)?
6. `files.default_content.export` without a user path — fixed server-chosen output path?

---

## Part C — long-lived flows: user-assertion renewal (fix the 60 s expiry)

> **Trigger (live test 2026-12-26):** after the queue fix (Part A's sibling change in
> `AiCompletionQueue`), a chat whose generation or queue wait outlives the assertion lifetime (60 s) fails
> again with `Unauthenticated: Invalid user assertion` — the assertion is minted once per browser request
> and never renewed. This part is **core + SDK**, not AI-only.

### C0. Problem

- `ModuleAssertionKeyRing.DefaultLifetime = 60 s` (`Core.Server/Supervisor/ModuleAssertionKeyRing.cs`).
- `ModuleAppProxyTransformer` (`Core.Server/Proxy/ModuleAppProxy.cs` ≈ L778) mints the assertion for a
  proxied `/apps/<module>/…` request with that default lifetime.
- `ModuleUserAssertionMiddleware` (`Core.Grpc/ModuleUserAssertionMiddleware.cs`) verifies it and publishes the
  **raw token string** in `ModuleUserAssertionContext` (an `AsyncLocal<string?>`).
- Every module→core call in that flow attaches that same token
  (`ModuleIdentityMetadata.Create` → `ModuleUserAssertionContext.Current`).
- Any flow that runs longer than 60 s therefore starts failing: AI streaming replies, a queued AI
  completion waiting behind another generation, tool loops, the compaction background lane, long file
  operations in any module.
  - In the AI module it degrades to the config fallback (`ApiBaseUrl` → `localhost:11434` → connection
    refused → *"The assistant request failed."*).
- Core→module gRPC calls (`AiGrpcApiClient.UserCallOptions`, `FilesGrpcApiClient`, …) mint a fresh assertion
  **per call** (`_assertions.Mint(...)`), so only the module→core direction is affected.

### C1. Decisions (Part C)

| #   | Decision | Choice |
| --- | -------- | ------ |
| C1  | Approach | **Renewable assertion** — a module-scoped `RenewUserAssertion` RPC; still no long-lived tokens. |
| C2  | Renewal gate | The core accepts a renewal only for a **currently valid** assertion (same signature + `aud` + `exp` check as `ModuleUserAssertions.TryVerify`), from the module authenticated by its own identity (`dnc-module-id`), and only when `aud` equals that calling module. |
| C3  | Chain cap | The assertion gains an `iat` (issued-at) claim **copied unchanged** on renewal; renewal is refused once `now − iat > MaxRenewalChain` (12 h for `ui` / `ui-read`, 1 h otherwise). A stolen token can only be renewed while valid and never beyond the chain cap. |
| C4  | Wire | `rpc RenewUserAssertion (RenewUserAssertionRequest) returns (RenewUserAssertionResponse)` in `Core.Grpc/Protos/module_api.proto`; listed in `CapabilityCatalog.SelfServiceMethods` (like `ReportHealth`, `CheckUserConsent`, `GetGrantedScopes`) — it concerns the caller's own assertion, not another module's data. |
| C5  | Module context | `ModuleUserAssertionContext` holds a **mutable holder object** in the AsyncLocal (not a string) so a refresh is visible to the whole flow and to tasks that share the holder (the AI queue item). |
| C6  | When to renew | Lazily, in a module→core gRPC client interceptor: when the token is missing/expired or expires within a 20 s margin, call `RenewUserAssertion` (single-flight per holder), update the holder, then attach the fresh token. |
| C7  | Keep-alive for waiting flows | `ModuleUserAssertionMiddleware` runs a periodic refresh while the request is open (every 45 s, same single-flight) so the token cannot expire during a wait (e.g. queued behind another generation) and the holder a queue item captured is still valid when the item starts. Stops when the request ends. |
| C8  | Failure mode | Renewal failure → keep today's behaviour (`Unauthenticated`); log once per flow; **never** fall back to module scope. |
| C9  | No bypass | No grace window for expired tokens, no module-scope capability calls, no re-mint without a valid token — that would break the "only the core names a user" invariant (D5). |
| C10 | Audit | Renewals are logged/counted at debug; no audit row per renewal (volume); the capability calls they enable are already audited. |

### C2. Alternatives considered

| Alternative | Why rejected |
| --- | --- |
| Raise `DefaultLifetime` to 30–60 min | Wider stolen-token window; still breaks flows longer than the new limit (a queue wait is unbounded). May still be raised modestly (e.g. 5 min) as defence in depth, but is not the fix. |
| Module asks the core to mint an assertion for a user id | Lets any module name any user — the exact thing the assertion prevents. |
| Accept a recently expired token (grace window) | Weakens the expiry property. |
| Retry without an assertion (module scope) | Capability calls would answer `Forbidden` / empty user; never a silent downgrade. |

### C3. Design

#### C3.1 RPC

```proto
rpc RenewUserAssertion (RenewUserAssertionRequest) returns (RenewUserAssertionResponse);

message RenewUserAssertionRequest  { string assertion = 1; }
message RenewUserAssertionResponse { string assertion = 1; bool success = 2; }
```

- Handler `ModuleApiV1Service.RenewUserAssertion`: module identity is already verified by
  `AuthenticationInterceptor`; take `ModuleId` from `UserState`; `_assertionKeyRing.TryValidate` (as
  `CallerContextInterceptor` does); enforce the chain cap; mint a new token with the same `sub`/`aud`/`op`
  and the original `iat`.
- `ModuleAssertionKeyRing.Mint`: add optional `issuedAt` (default now, copied into `iat`); add a `Renew`
  helper; `ModuleUserAssertion` gains `IssuedAtUnixSeconds` (`"iat"`).
- Refusal → `RpcException(Unauthenticated, "assertion renewal refused")`.

#### C3.2 Module context + refresh

- `ModuleUserAssertionContext`: `AsyncLocal<ModuleUserAssertionHolder?>`; `Current` reads `holder?.Token`;
  `Set(token)` creates a holder (or accepts an existing holder for sharing) and returns a restore scope.
- `ModuleAssertionRefreshInterceptor` (in `DotNetCloud.Core.Grpc`, wired by the existing
  `AddModuleUserAssertionAccessor()` / `UseModuleUserAssertion()` calls modules already make): before each
  module→core call, if the holder's token is due → `RenewUserAssertion` (single-flight, recursion guard on
  the renewal call itself) → update the holder → attach the fresh token.
- `ModuleUserAssertionMiddleware`: while `await _next(context)` runs, a `PeriodicTimer` (45 s) renews the
  holder in place; disposed when the request ends; cancelled on abort.
- AI `AiCompletionQueue`: the `QueueItem` stores the **holder** captured at enqueue (instead of the token
  string) → when the worker later runs the item, it sets that holder and sees the renewed token.

#### C3.3 Bounds

| Bound | Value |
| --- | --- |
| Assertion lifetime (unchanged) | 60 s |
| Renewal margin | 20 s before expiry |
| Keep-alive interval | 45 s (must stay < 60 s) |
| `MaxRenewalChain` | 12 h for `ui` / `ui-read`; 1 h for other operations (measured from the original `iat`) |

### C4. Phases and deliverables (Part C)

#### Phase 12 — core renewal RPC

- ✓ `ModuleUserAssertion.IssuedAtUnixSeconds` (`iat`) + `ModuleAssertionKeyRing.Mint(issuedAt)` / `Renew`
- ✓ proto: `RenewUserAssertion` request/response in `module_api.proto`
- ✓ `ModuleApiV1Service.RenewUserAssertion`: validate, chain cap, re-mint (module identity from the transport)
- ✓ `CapabilityCatalog.SelfServiceMethods`: add `RenewUserAssertion`
- ✓ tests: a valid token renews with same `sub/aud/op`, same `iat`, new `exp`/`jti`; expired / malformed / other-module tokens refused; chain cap enforced

#### Phase 13 — SDK + Core.Grpc (all modules)

- ✓ `ModuleUserAssertionContext` mutable holder (update `ModuleUserAssertionMiddleware`, `ModuleUserAssertionGrpcInterceptor`, `ModuleUserAssertionAccessor`)
- ✓ `ModuleAssertionRefreshInterceptor` (module→core calls; single-flight; recursion guard)
- ✓ `ModuleUserAssertionMiddleware` keep-alive refresher (45 s while the request is open)
- ✓ wire into the SDK registration and the module API client channel
- ✓ tests: a token expiring mid-flow is renewed transparently; concurrent calls renew once; renewal failure stays `Unauthenticated` (no downgrade); keep-alive stops when the request ends

#### Phase 14 — AI module

- ✓ `AiCompletionQueue.QueueItem` stores the holder; worker sets it before running the item
- ✓ verify: a stream longer than 60 s keeps calling core; a queued item waiting > 60 s still acts for its user; the compaction background lane keeps working (automated tests; live check pending)

#### Phase 15 — docs + live verification

- ✓ `docs/modules/MODULE_SECURITY.md` — assertion lifetime + renewal (gate, chain cap)
- ✓ `docs/guides/MODULE_DEVELOPMENT.md` — modules get renewal transparently; do not cache the token string
- ☐ live: chat reply > 60 s; two chats queued behind each other; compaction during idle — no `Invalid user assertion` in the log

---

## Part D — richer file content access (documents, spreadsheets, content search, multi-file)

> **Trigger (live test 2026-12-26):** the assistant can list files and read plain-text content, but reported it
> cannot look inside `Checkbook Register - 2025.ods`, `mind-the-seam-complete.pdf` or `Blue Chicken Eggs.docx`,
> can only search file **names** (not content), and asked for cross-file synthesis.

### D0. What the assistant asked for → what the platform has → what to add

| # | Assistant's ask | Platform today | Plan |
| --- | --- | --- | --- |
| 1 | Spreadsheet analysis (Excel / ODS / CSV) | CSV is text → `files.read` works; XLSX/XLS/ODS extraction exists in the extraction worker but no file tool uses it | `files.sheet` tool + extraction RPC (§D3) |
| 2 | Document summarisation / QA (PDF / DOCX) | `PdfContentExtractor` (PdfPig), `DocxContentExtractor` (OpenXml), PPTX/ODF/RTF/HTML extractors exist; the AI `files.read` refuses binary MIME | `files.read_document` tool + extraction RPC (§D2) |
| 3 | Cross-file synthesis (several folders) | `files.list` / `files.search` can be called repeatedly; context is token-budgeted and compacted (AI 2.1.0) | `files.read_many` + per-message read budget (§D5) |
| 4 | Content ("semantic") search | Core has a **full-text** index (`Core.Search`: `SearchQueryService`, `ISearchProvider` SQL Server/PostgreSQL, `SearchVisibilityFilterBuilder`, `/api/v1/search`); Files content is indexed. The AI's `files.search` only matches **names** | `files.search_content` tool + module-facing search RPC (§D4); embeddings/vector search deferred (§D6) |
| 5 | File creation / modification | Part A (this plan) | Part A |

### D1. What exists today (reuse)

| Piece | Where | Note |
| --- | --- | --- |
| Extraction library + extractors | `src/Core/DotNetCloud.Core.Search.Extraction/Extractors/` — `PdfContentExtractor` (PdfPig), `DocxContentExtractor`, `XlsxContentExtractor` (NPOI), `XlsContentExtractor`, `OdfContentExtractor` (odt/ods), `PptxContentExtractor`, `RtfContentExtractor`, `HtmlContentExtractor`, `MarkdownContentExtractor`, `PlainTextExtractor`; `ContentExtractionService` | runs in the **process-isolated extraction host** (`DotNetCloud.Core.Search.Extraction.Host`, `ExtractionGrpcService`) — not in Core.Server |
| Core-side extraction client | `Core.Server/Grpc/Clients/ExtractionGrpcClient.cs` implementing `Core.Search.IExtractionService.ExtractAsync(byte[] content, string mimeType, ct)` → `ExtractedContent { Text, Metadata }` | registered in `Program.cs` (≈ L465); used by `SearchIndexingService` |
| Full-text search | `Core.Search/Services/SearchQueryService.cs`, `PostgreSqlSearchProvider`, `SqlServerSearchProvider`, `SearchQueryParser` (quoted, `in:module`, `type:`, exclusions), `SnippetGenerator`, `SearchVisibilityFilterBuilder`; REST `SearchController` (`GET /api/v1/search`, `suggest`, `stats`, admin reindex) | already indexes Files content via `SearchIndexingService` → `IExtractionService` |
| Module API | `module_api.proto` has `SubmitSearchIndex` (module→core, a module submits **its own** index entries) but **no search-query RPC and no extraction RPC** | the gap |
| AI file tools | `AI.Data/Services/Tools/Files*Tool.cs`, `AiFileToolBase`, `AiFileText` (text gate), `AiFileToolDefaults` (32 000 char read cap, 2 MB whole-file cap) | the read tools refuse binary |

### D2. Decisions (Part D)

| # | Decision | Choice |
| --- | --- | --- |
| D1 | Extraction brokered by the core | New module-facing RPC `ModuleApi/ExtractFileText` — capability `IFileDirectory`, consent `files:read`, same per-node permission check as `DownloadFile`; the core fetches the bytes through the Files client and calls its `IExtractionService` (`ExtractionGrpcClient`) — the existing out-of-process worker. No new dependency in the AI module. |
| D2 | Search brokered by the core | New module-facing RPC `ModuleApi/SearchContent` — capability `IFileDirectory`, consent `files:read`, **visibility filtered** through `SearchVisibilityFilterBuilder` for the acting user (own / shared / visible). |
| D3 | No new capability / consent | Both ride `IFileDirectory` + `files:read` (granted on `cloud` 2026-12-26); no new admin grant. `IFileWriter` stays for writes (Part A). |
| D4 | Bounded results | Extraction: `offset`, `max_chars` (default 8 000, cap 32 000), returns `total_chars` + `truncated`; one call never returns a whole large PDF. Sheet ranges bounded (rows × cols). |
| D5 | Untrusted wrapping | Extracted text and search snippets are wrapped `<document … untrusted="true">` like `files.read` output; one audit row per access. |
| D6 | Full-text now, embeddings later | "Semantic" = the existing full-text index for v1. Embedding/vector search (Ollama embeddings + vector store + index migration) is a separate future phase (§D6). |
| D7 | Cross-file | The agent loop already calls tools repeatedly; add a per-message read budget (e.g. 6 reads / 3 files) and a `files.read_many(nodeIds[])` tool bounded by the same caps, so "compare Finance and Writing" works within the context budget. |
| D8 | Spreadsheets | `files.sheet` with `action = list_sheets | read_range` (sheet name, `from_row` + `max_rows`), returned as a compact TSV/JSON table (untrusted) instead of a whole-sheet dump; CSV stays `files.read`. |

### D3. Design

#### D3.1 Extraction RPC

```proto
rpc ExtractFileText (ExtractFileTextRequest) returns (ExtractFileTextResponse);

message ExtractFileTextRequest {
  string node_id = 1;
  int32 offset = 2;      // characters into the extracted text
  int32 max_chars = 3;   // 0 = default (8 000), cap 32 000
}
message ExtractFileTextResponse {
  bool found = 1; bool success = 2; string error = 3;
  string text = 4; int32 total_chars = 5; bool truncated = 6;
  string mime_type = 7; string metadata = 8;   // JSON: page count, sheet list …
}
```

- `ModuleApiV1Service.ExtractFileText` → `RequireActingUser` → capability/consent (interceptor) → core Files client download (same permission path as `DownloadFile`) → `IExtractionService.ExtractAsync(bytes, mimeType)` (extraction host) → slice `[offset, offset+max_chars)` → return.
- Size gate before extraction (e.g. refuse > 10 MB with a clear message); extraction failure / unsupported MIME → `success = false` with a short reason.

#### D3.2 Search RPC

```proto
rpc SearchContent (SearchContentRequest) returns (SearchContentResponse);
message SearchContentRequest { string query = 1; string scope = 2; int32 page = 3; int32 page_size = 4; }
message SearchContentResponse {
  bool success = 1; int32 total = 2;
  repeated SearchContentHit items = 3;   // node_id, name, path_hint, snippet, score
}
```

- Uses `SearchQueryService.SearchAsync` with the acting user's visibility filter and the `files` module filter; snippets via `SnippetGenerator`.
- Query length cap, page size cap (e.g. 10).

#### D3.3 AI tools

| Tool | Arguments | Result |
| --- | --- | --- |
| `files.read_document` | `fileId`, `offset?`, `maxChars?` | bounded extracted text for pdf / docx / pptx / odt / rtf / html |
| `files.sheet` | `fileId`, `action` (`list_sheets` \| `read_range`), `sheet?`, `fromRow?`, `maxRows?` | sheet list or compact table rows (TSV) |
| `files.search_content` | `query`, `page?` | content matches: file name, path hint, snippet, score |
| `files.read_many` | `fileIds[]` (≤ 3–6) | concatenated bounded excerpts with per-file headers |

- Availability: chat mode, asserted user, `files:read` consent (existing `AiFileToolBase` guards).
- If the extraction host is unavailable, `files.read_document` / `files.search_content` should say so instead of failing opaquely.

### D4. Spreadsheet details

- XLSX/XLS → NPOI (`XlsxContentExtractor` / `XlsContentExtractor` already there); ODS → `OdfContentExtractor`.
- `files.sheet` needs **structured rows**, not the flattened extractor text → the extraction RPC returns a JSON metadata block (`sheets`, `rows`) or a dedicated sheet-extraction method; decide in implementation (open question 1).
- Safety bounds: `maxRows` default 50 (cap 200), `maxCols` 30.

### D5. Cross-file synthesis

- `files.read_many` + a per-message read budget; the session-state block (`AiContextPromptBuilder`) can note "files read this turn".
- Reads go through the existing context budget/compaction machinery (AI 2.1.0).

### D6. Embedding / semantic search (future)

- Full-text only matches what the analyzer indexed. True semantic search needs: embeddings (Ollama `/api/embeddings` or a configured provider), a vector store (SQL Server `VECTOR` / pgvector), an index job + migration — out of scope here; track as a follow-up phase.

### D7. Phases and deliverables (Part D)

#### Phase 16 — core extraction RPC

- ✓ `ExtractFileText` proto + `ModuleApiV1Service` handler (capability/consent by interceptor, Files permission via download, `IExtractionService` call, slicing, caps); plus `ExtractSheet` with `SpreadsheetRangeExtractor`
- ✓ tests: text file, docx, pdf, unsupported MIME, over-cap, missing node, no consent

#### Phase 17 — core content-search RPC

- ✓ `SearchContent` proto + handler (`SearchQueryService`, visibility filter, module filter, snippet, caps)
- ✓ tests: query → hits filtered by visibility, snippet present, empty query refused

#### Phase 18 — AI tools

- ✓ `FilesReadDocumentTool`, `FilesSheetTool`, `FilesSearchContentTool`, `FilesReadManyTool` (+ registration; schema cap check)
- ✓ sheet-extraction support (structured rows) as needed
- ✓ read budget per message; untrusted wrapping; audit; error messages
- ✓ tests: tool definitions fit the schema cap; extraction/search happy paths; consent/capability error mapping; binary/oversize refusals

#### Phase 19 — docs + live verification

- ✓ `docs/modules/AI_ASSISTANT.md` file-tool table; `docs/modules/MODULE_SECURITY.md` §7.1 (reader tools list)
- ☐ live: read `mind-the-seam-complete.pdf` (excerpt + offset), `Blue Chicken Eggs.docx`, `Checkbook Register - 2025.ods` (sheets + range), content search for a word inside a document, cross-folder question

### D8. Open questions (Part D)

1. Structured sheet extraction: extend `ExtractFileText` metadata, or a separate `ExtractSheetRange` RPC?
2. Does `SearchContent` reuse the existing index only (content already extracted/indexed), or extract on demand when not indexed?
3. Should `files.read_document` accept PDF page numbers instead of character offsets?
4. `files.read_many` size limit and per-message budget numbers.
5. Embedding search: adopt now (Ollama embeddings) or defer? Which vector store for SQL Server vs PostgreSQL?
6. Behaviour when the extraction host (`dotnetcloud.extraction`) is down — degrade with a message, or queue?

