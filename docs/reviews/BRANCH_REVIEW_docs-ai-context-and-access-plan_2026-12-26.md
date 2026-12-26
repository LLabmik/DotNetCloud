# Branch review — AI context management, file access and admin operations

- **Branch:** `docs/ai-context-and-access-plan`
- **Base:** `main` (`1179de5b`)
- **Range:** `main...HEAD` — 3 commits, 156 files, +18,204 / −453
  - `cb4d2e1d` docs(ai): plan context budgeting, file access and admin operations
  - `72762924` feat(ai): context budgeting, compaction and visibility
  - `9c2cf6fb` feat(ai): admin mode and privileged admin operations
- **Reviewed:** 2026-12-26
- **Reviewer:** GitHub Copilot (code review)
- **Method:** static read of the full `main...HEAD` diff, plus cross-checks against
  `docs/AI_CONTEXT_AND_ACCESS_PLAN.md` and the repo's security static-analysis rules.
  **No build or test run was performed as part of this review** — run the suites and the live
  admin chat flow after the fixes below.

Use ☐ / ✓ to track the implementation (see §6 for the suggested order).

### Implementation status — 2026-12-26

- ✓ **H1–H7** fixed, each with regression tests (`AiTokenEstimatorTests`, `AiToolExecutorTests`,
  `AiAdminToolsTests`, `AiContextManagerTests`, `AiChatServiceTests`, `OllamaClientTests`,
  `AdminOperationsCatalogTests`, `AiCompletionQueueTests`, `AiSettingsProviderTests`, `FileToolsTests`).
- ✓ **§4.1–§4.4** implemented (every bullet marked ✓). Highlights: atomic confirmation claim via a
  `Status` concurrency token; streaming context-limit recovery and length-truncation notice; tool
  metadata wrapped in the untrusted document envelope with raw-char continuation offsets; Serilog
  level-token log filtering; bounded log ring buffer; single upload cap inside
  `ModuleFileAccessService.SaveAsync`; numeric enum values rejected via `Enum.IsDefined`; SDK REST
  client attaches the ambient user assertion and routes `UpdateModuleFile` through the error pipeline.
- ✓ Most §5 nits implemented; ☐ items left: dead `AdminOperationOutputGuard.Tail`, and malformed
  `parentId` handling outside the REST upload path.
- ✓ **Pre-existing issues surfaced** fixed: media-folder authorization (`ScanMediaFolders` checks
  `IsEnabled` + group grants via `IShareAccessMembershipResolver`), `CreateFolder` delegates to
  `IFileService` (path/uniqueness/sync/events), `MoveNode`/`RenameNode` delegate to `IFileService`
  (descendant `MaterializedPath` rewritten), `ListVisibleAsync` rejects `shared` scope on an owned
  folder, and `StartsWith` path guards replaced with `IndexOf` in `FileService`, `DownloadService`
  and `DefaultUserContentStore`. Regression tests added in `FilesGrpcServiceSecurityTests` and
  `FileVisibilityTests`.
- ✓ `dotnet build DotNetCloud.CI.slnf`, the AI/Files/Core/SDK test suites pass. ☐ Live admin chat
  flow (plan D6) and the Part A warm-reload measurement are still pending — no live run was done.

---

## 1. What this change does

Implements Parts B–D of `docs/AI_CONTEXT_AND_ACCESS_PLAN.md`:

- **Context management** — token accounting (`PromptTokens`, `ContextTokens`), token-budget
  selection replacing the character cap, `IAiContextManager` compaction (rolling summary +
  durable watermark + session state), the four compaction trigger points, a background queue lane,
  and the context usage indicator + **Compact now** endpoint.
- **Tool calling** — Core DTOs, proto, entity columns/migrations, Ollama `tools` payload, the
  tool executor with caps/trimming, the agent loop, and read-only AI file tools behind
  `IFileDirectory` + `files:read` consent (with untrusted `<document>` wrapping and per-access audit).
- **Shared file visibility** — permission-based module-facing file listing (own / shared / visible)
  in Files + Core, using `IPermissionService` instead of owner-only filters.
- **Admin operations** — new `DotNetCloud.Admin.Operations` library (CLI + core capability share
  it), privileged `IAdminOperations` capability with a per-call Administrator check and audit,
  allowlisted admin tools with two-phase tool-call-bound confirmation, `Conversation.Mode`, and the
  admin-mode toggle + Confirm/Decline UI.
- **Request surface** — `AiGrpcService` moved onto `IModuleUserAssertionAccessor`; payload `user_id`
  fields removed.

---

## 2. Architecture & convention checks — verified clean

- **gRPC-only inter-module communication.** `Core.Server` has no reference to any module `*.Host`
  project; Files is reached only through `IFilesApiClient`; admin operations only through the
  `IAdminOperations` capability.
- **Capability catalogue.** `IAdminOperations` is Privileged and mapped to `ExecuteAdminOperation`;
  `IFileDirectory`/`IFileWriter` Restricted; `CapabilityCatalog` maps every new RPC. The REST facade
  runs the same `_access` interceptor against the canonical method path, so `POST /admin/operations`
  is gated by the same catalogue entry.
- **Consent.** `files:read` is enforced in `ModuleFileAccessService` (`RequireConsentAsync`) on the
  core-brokered file path; the manifest declares `IFileDirectory` + `files:read`.
- **Admin gate.** `CoreAdminOperationsService` checks the acting user's Administrator role on every
  call (in a scope), rejects inactive/unknown users, and audits every outcome including refusals.
- **Path containment.** `AdminOperationsService.ResolveContainedPath` uses `Path.GetFullPath` +
  `IndexOf` prefix guard on the same variable (matches the security instruction).
- **No shell/process spawn** in `DotNetCloud.Admin.Operations`; no `Console` dependency.
- **New REST endpoints** (`compact`, `mode`, `confirm`, `decline`) scope to the asserted user;
  confirm/decline verify conversation ownership + `RequestedByUserId`. No IDOR found.
- **Blazor rules.** `Ai.razor` has no `@code`/`<style>`; icons via `MaterialIcon`; only single-declaration
  inline styles; markdown sanitized (no XSS); SSE framing is single-line JSON + `[DONE]`.
- **Migrations.** All four new migrations exist for both SQL Server and PostgreSQL with matching
  designers/snapshots.

---

## 3. Must fix (High)

### H1. Infinite loop in token-budget truncation on surrogate pairs

- **Where:** `src/Modules/AI/DotNetCloud.Modules.AI/Services/AiTokenEstimator.cs:70-86`
  and `src/Modules/AI/DotNetCloud.Modules.AI.Data/Services/AiToolExecutor.cs:203-225`
- **What:** `mid` is decremented in place when it lands on a low surrogate, then `low = mid + 1`
  is set from the decremented value — the loop repeats the same state forever.
- **Why it matters:** Any emoji / non-BMP character at the truncation boundary spins a request
  thread (CPU). Reachable from file excerpts, tool output, and oversized-message truncation.
  Repro: `TruncateToTokenBudget("ab😀", 1)`.
- **Fix:** keep a separate `cut` for slicing and advance `low` with the original `mid`:

  ```csharp
  var cut = mid;
  if (cut > 0 && cut < content.Length && char.IsLowSurrogate(content[cut]))
      cut--;
  var candidate = content[..cut].TrimEnd() + suffix;
  if (EstimateTokens(candidate) <= maxTokens)
  {
      best = candidate;
      low = mid + 1;   // original mid guarantees progress
  }
  ```

  Apply the same in `TruncateWithContinuation`.
- **Test:** emoji/surrogate-pair regression in `AiTokenEstimatorTests` and `AiToolExecutorTests`.

### H2. Two-phase admin confirmation is not atomic (mutating op can execute twice)

- **Where:** `src/Modules/AI/DotNetCloud.Modules.AI.Data/Services/AiAdminConfirmationService.cs:153-233`
  (`ConfirmAsync`) and `:254-308` (`DeclineAsync`)
- **What:** `ConfirmAsync` reads the row, checks `Status == Pending`, calls
  `ExecuteAdminOperationAsync`, and only afterwards writes `Confirmed`. There is no concurrency token
  or transaction.
- **Why it matters:** Two concurrent `/confirm` calls (double-click, retry, two tabs) both see
  `Pending` and both execute `module.restart`/`stop`/`rollback`. A concurrent `DeclineAsync` can
  overwrite an executed confirmation; if the final `SaveChangesAsync` fails the proposal stays
  `Pending` and re-executes.
- **Fix:** claim atomically before executing, e.g. a conditional update
  `UPDATE AdminOperationConfirmations SET Status='running' WHERE Id=@id AND Status='pending'` and
  require exactly 1 affected row (or a `RowVersion`/concurrency token + `DbUpdateConcurrencyException`).
  Use the same conditional transition in `DeclineAsync`. Record the terminal outcome after execution.
- **Test:** concurrent confirm test; decline-vs-confirm race test.

### H3. Hard-drop erases the rolling summary even when nothing was dropped

- **Where:** `src/Modules/AI/DotNetCloud.Modules.AI.Data/Services/AiContextManager.cs:579-589`
- **What:** `conversation.Summary = null; SummaryUpdatedAt = now; ContextTokens = null;` run
  unconditionally, even when `dropped.Count == 0` (so the watermark is unchanged).
- **Why it matters:** Messages at/before the old watermark are skipped by `GetActiveMessages`, and the
  summary that covered them is now gone — permanent conversation-history loss. Reachable from
  `RecoverFromProviderErrorAsync` and the compaction fallback.
- **Fix:** only clear/advance summary fields inside `if (dropped.Count > 0)`; otherwise return the
  current state without mutating.
- **Test:** `HardDrop` with a single unit (nothing droppable) keeps the existing summary.

### H4. Streaming path never handles context-length errors / `done_reason: "length"`

- **Where:** `src/Modules/AI/DotNetCloud.Modules.AI.Data/Services/AiChatService.cs:456-470` (streaming
  consumer) vs `:824-832` (non-streaming recovery only); `OllamaClient.cs:85-88, 123-139`
- **What:** `AiContextLimitException` is caught only in `CompleteNonStreamingRoundAsync`. The
  streaming path never calls `RecoverFromProviderErrorAsync`, and `ChatStreamingAsync` never detects
  `DoneReason == "length"`.
- **Why it matters:** An HTTP context overflow tears down the SSE stream instead of recovering; a
  length-truncated answer is silently treated as complete. Conversely, treating every
  `done_reason=length` as a *prompt* overflow triggers a destructive history hard-drop when the actual
  cause is `num_predict` (output) truncation.
- **Fix:** detect `DoneReason == "length"` in `ChatStreamingAsync`; distinguish prompt-context
  overflow from output-length truncation; wrap the streaming round in a one-shot recovery that
  rebuilds the request after `RecoverFromProviderErrorAsync`; add streaming tests for both paths.

### H5. Streaming tool-round-limit re-sends the whole answer (duplicated text)

- **Where:** `src/Modules/AI/DotNetCloud.Modules.AI.Data/Services/AiChatService.cs:593-628`
- **What:** Non-final chunks are both yielded and appended to `activeContent`. When `hitToolLimit`
  is true the synthetic `Done` chunk sets `Content = finalContent` (the entire accumulated answer +
  notice), so the client concatenates the answer twice.
- **Fix:** send only the notice (or empty content) in the synthetic `Done` chunk.
- **Test:** final round returns tool calls and non-empty streamed text.

### H6. Output guard misses quoted / JSON credentials

- **Where:** `src/Core/DotNetCloud.Admin.Operations/AdminOperationOutputGuard.cs:16-20`
- **What:** `@"\b(password|pwd|secret|token|api[_-]?key|...)\b\s*[=:]\s*[^\s;,""']+"` requires the
  delimiter immediately after the keyword and excludes quotes; `"password":"hunter2"` (Serilog
  `{Properties:j}` default), `Password="x"`, `dbPassword=x` (no `\b` before `Password`) and
  `Authorization: Basic …` are not redacted.
- **Why it matters:** This is the last line of defence before attacker-influenced log text reaches
  the model and audit detail.
- **Fix:** allow optional quotes both sides and compound-key prefixes; add
  `Basic\s+[A-Za-z0-9+/=]{8,}` and PEM private-key patterns. Also: `SensitiveEnvironmentMarkers`
  contains `"PWD"`, which on Linux is the working directory (over-redaction) — scope it to Windows
  or exclude `PWD`/`OLDPWD` on Unix.
- **Test:** hostile-input cases for `{"password":"x"}`, `Password="x"`, `dbPassword=x`,
  `Authorization: Basic …`.

### H7. `ConfirmAsync` does not re-check admin mode; `ProposeAsync` reuses decided confirmations

- **Where:** `AiAdminConfirmationService.cs:115-190` (confirm) and `:65-77` (propose)
- **What:**
  - `ConfirmAsync` never verifies `conversation.Mode == ConversationModes.Admin` (plan D4 says
    re-checked on every use). A pending proposal survives a switch back to chat mode.
  - `ProposeAsync` returns any existing `(ConversationId, ToolCallId)` row regardless of `Status`.
    Local models reuse short ids like `call_0`, so a decided confirmation is returned and can never
    be confirmed again.
- **Fix:** require admin mode in `ConfirmAsync` and expire pending proposals on mode change; only
  reuse `Pending` rows in `ProposeAsync` (or include the assistant message id in the key); validate
  and cap `ToolCallId`/`ModuleId` lengths (message column 128 vs confirmation column 200).
- **Test:** mode-switch-before-confirm; reused tool-call id after a decided confirmation.

---

## 4. Should fix (Medium)

### 4.1 Admin / audit / operations

- ✓ **Audit records `Administrator` for denied callers** —
  `CoreAdminOperationsService.cs:225-228` always passes `[SystemRoleNames.Administrator]` as the
  `CallerContext` roles, including on `Forbidden` rows. Resolve the user's actual roles or leave the
  list empty on denial; add a test.
- ✓ **Post-execution audit uses the request cancellation token** —
  `CoreAdminOperationsService.cs:140` (contrast `:124`). A disconnect after a mutation drops the audit
  row (`AuditLogService` swallows OCE). Use `CancellationToken.None`; catch OCE in `AuditAsync`.
- ✓ **Role lookup outside the error boundary** — `CoreAdminOperationsService.cs:64-92`. Identity-store
  outage escapes unhandled and unaudited; wrap in the same try/catch and fail closed.
- ✓ **`logs.tail` level filter never matches the real format** —
  `AdminOperationsService.cs:857-876` checks `[INF]`/`Information`, but the Serilog template is
  `[timestamp INF]` (`SerilogConfiguration.cs:69`), so level-filtered output is empty/false-positive.
- ✓ **`logs.tail` buffers the whole log** — `AdminOperationsService.cs:561-575` reads every matching
  line (100 MB cap) before `TakeLast`+`SanitizeAndLimit`. Stream from the end with a bounded ring
  buffer / per-line cap.
- ✓ **`ExecuteAdminOperation` reads `CallerContext` directly** —
  `ModuleApiV1Service.cs:1275-1300` instead of `RequireActingUser(context)` (inconsistent; module-scope
  caller becomes `Guid.Empty`). Low risk today (core rejects `Guid.Empty`) — use the helper.
- ✓ **`AdminOperationsCatalog` module id regex accepts trailing newline** —
  `AdminOperationsCatalog.cs:12-15` (`$` matches before `\n`); use `\A…\z` and share it with the CLI.
- ✓ **`VersionStringComparer` is not semver-aware** — `AdminOperationsService.cs:945-965`; prefer the
  existing `ModuleStoreVersionComparer` (regression from the CLI extraction).
- ✓ **`service.status` reads non-existent `Modules:Enabled`** — `CoreAdminOperationsService.cs:169`.
- ✓ **Cancellation swallowed in probe helpers** — `AdminOperationsService.cs:219-226, 885-915`;
  guard catches with `when (!cancellationToken.IsCancellationRequested)` and rethrow OCE.

### 4.2 Context / tools / prompt-injection

- ✓ **File metadata outside the untrusted envelope** — `files.search` / `files.list` / `files.get_meta`
  return user-controlled (possibly other-user) names as raw JSON; the `<document untrusted="true">`
  rule only covers document content. Wrap metadata output or extend the rule/envelope.
- ✓ **Rolling summary laundered from untrusted content into the system prompt** —
  `AiContextManager.cs:28-32, 623-642`; `SummaryPrompt` omits the untrusted-document rule, and the
  model-written summary is later inserted as trusted `ROLLING SUMMARY`. Add the rule/marking and
  treat the summary as untrusted.
- ✓ **`files.read` continuation offsets wrong after truncation/control-char stripping** —
  `AiToolExecutor.cs:247-251`, `FilesReadTool.cs:182-198`, `AiFileText.cs:193-198`. `startOffset +
  keptChars` counts the `<document>` header; a zero-length stripped range repeats the same offset.
  Track raw consumed chars; wrap after truncation (and close the envelope).
- ✓ **Request trimming can split tool calls from tool results** — `AiChatService.cs:771-791`. Group
  into units (as compaction does) and drop orphans.
- ✓ **Projected tokens omit tool schemas and extra tool results** —
  `AiContextManager.cs:703-735`, `AiChatService.cs:755-759`. Include tool definitions and all new
  messages since the measured prompt.
- ✓ **Unbounded tool-call fan-out per assistant message** — `AiChatService.cs:304, 309, 868`.
  `MaxToolRounds` caps rounds, not calls per message; cap calls per round/turn.
- ✓ **Queue: cancelled-while-queued streaming reader never completes; Dispose races worker** —
  `AiCompletionQueue.cs:129-137, 284-290`. Complete the reader with cancellation and dispose per-item
  CTS; wait for/catch the worker on dispose.
- ✓ **Ollama streaming timeout not applied to stream reads** — `OllamaClient.cs:118-139`
  (`ResponseHeadersRead` returns at headers; reads use the caller token). Use `effectiveToken`;
  also don't log the raw provider line at Warning (`:158` — log length + exception type).
- ✓ **Non-streaming path returns only the last admin confirmation; no partial-turn persistence** —
  `AiChatService.cs:281-360`. Return/emit all confirmations; add `finally` persistence like streaming.
- ✓ **Settings validation** — `AiSettingsProvider.cs`: no cross-field invariants
  (`OutputReserve + SafetyMargin < HighWater ≤ ContextWindow`, `LowWater < HighWater`, absolute
  http/https URI, timeout vs the 5-min `HttpClient.Timeout`); `GetStringSettingAsync` swallows OCE
  and treats `""` config as a value instead of the default.
- ✓ **Broken tool-call history on round limit / mid-execution failure** — `AiChatService.cs:332-344`
  persists `ToolCallsJson` for calls never executed; clear it or append synthetic tool results.

### 4.3 Host / UI

- ✓ **SSE error handling** — `AiChatController.cs:251-253, 316-319`: `catch (InvalidOperationException)
  { Response.StatusCode = 404; }` maps provider failures to 404 and sets the status after the SSE
  response started (throws inside the catch). Emit an SSE error frame when `Response.HasStarted`.
- ✓ **No input validation / bounds** — create/rename/send requests have no `[MaxLength]` / non-whitespace
  validation (title > 500 → raw `DbUpdateException`/500; blank messages accepted).
- ✓ **UI captures a disposed `JsonElement`** — `Ai.razor.cs:404-416`: `root` from a disposed
  `JsonDocument` is captured by a deferred `InvokeAsync(() => ApplyContextFrame(root))`. `.Clone()`
  before dispatching. Also add a request-version guard in `OpenConversationAsync`, and clear
  compaction state/poll on delete.
- ✓ **gRPC methods require an assertion but the core client sends none** — `AiGrpcService.cs:298-392`
  vs `AiGrpcApiClient.cs:219-268`: `GetOllamaHealth`/`ListModels`/`GetSettings`/`UpdateSettings` now
  require `ResolveCaller()`, but the client still uses `DeadlineHeaders`. No current callers (latent);
  mint an assertion or allow module-scope for health/models. `UpdateSettings` still returns
  `Success = true` without persisting anything or an admin check.
- ✓ **SSE `toolCalls` PascalCase inner members** — `AiChatController.cs:275-301` uses default
  `JsonSerializer` options; use `JsonSerializerDefaults.Web`.
- ✓ **Confirm/decline error envelope** — `AiChatController.cs:415-449` returns `{success,status,message}`
  while the module client parses `{error:{code,message}}` (UI shows a generic message).
- ✓ **Private hostname in appsettings** *(pre-existing — not touched by this branch)* —
  `src/Modules/AI/DotNetCloud.Modules.AI.Host/appsettings*.json` contain a private host; should be
  `localhost` per the repo's committed-topology rule.

### 4.4 Files / cross-module

- ✓ **`ListVisibleAsync` has no page-size cap / overflow** — `FileService.cs:435-440`; clamp to 500
  and compute skip in `long`. `FilesGrpcApiClient` silently coerces an invalid scope to `Own` instead
  of failing.
- ✓ **REST upload cap bypass** — `ModuleFileAccessService.SaveAsync` / `ModuleRestApiService.cs:577-595`:
  `MaxUploadBytes` is enforced only on the gRPC streaming path; the REST `/files` POST spools the
  whole body before Files checks size. Enforce one cap inside `ModuleFileAccessService.SaveAsync`.
- ✓ **SDK REST client bypasses assertion/error pipeline** — `DncModuleRestClient.cs:439-474`
  (`UpdateModuleFileAsync` sends directly, never attaches the ambient assertion; `CreateFromEnvironment`
  never attaches it either).
- ✓ **Media scan status/cancel skip consent** — `ModuleApiV1Service.cs:1082-1135` omit
  `RequireFileConsentAsync` (proto says every media RPC needs `files:read`; status returns `CurrentFile`).
- ✓ **Numeric enum accepted for permission → behaves as `Full`** — `ModuleApiV1Service.cs:779-783`
  uses `Enum.TryParse` without `Enum.IsDefined`; `"99" >= Full` passes permission checks in
  `PermissionService`. Add `Enum.IsDefined` (and for `ShareType` in the legacy `CreateShare`).
- ✓ **`UpdateModuleFile` existence oracle** — `FilesGrpcService.cs:268-286` returns different answers
  for "not found" vs "not permitted"; collapse them (fail closed, identical response).
- ✓ **Unsanitized request/disk values in logs** — `FilesGrpcService.cs:735, 1205, 1546, 2518`,
  `FileService.cs:1541, 1576`, `DownloadService.cs:246` → wrap in `LogSanitizer.Sanitize(...)` and
  add hostile-name regression tests (rename/initiate/complete upload).

---

## 5. Nits (Low)

- ✓ `IAuditLogger.cs:10` still documents "Public — automatically granted", but `CapabilityCatalog`
  classifies it Restricted; `IFileDirectory`/`IFilesApiClient` docs still say "the user who owns the
  node" though shares are now readable.
- ✓ Proto: removed `user_id` fields are not `reserved`; `UpdateSettingsRequest.api_key` remains but
  is ignored.
- ✓ `/api/info` reports version `2.0.0` vs manifest `2.0.5` (`Program.cs:232`);
  `AiModuleManifest` remark still mentions only `IAuditLogger`/`IModuleSettings`.
- ✓ `AdminOperationOutputGuard.SanitizeAndLimit` can exceed its documented cap when `operation` is
  long; `Tail` is dead code. CLI has unused private helpers and a duplicate `Module {id}` header.
- ✓ Streaming poll loop allocates a fresh `Task.Delay(500)` each iteration;
  `service.status` creates a new `HttpClient` per call and doesn't dispose the response;
  `Process.GetProcessById` catches only `ArgumentException`.
- ☐ Inconsistent `ModuleId`/`Guid.Empty` handling across file RPCs (malformed parent silently becomes root).
- ✓ `AiToolRoundLimit`/exception path can leave an orphan assistant `tool_calls` message with no
  tool results; `AiContextManager.HasPendingToolCall` has a dead `role == "tool_call"` branch.

### Pre-existing issues surfaced (not introduced by this branch, but the branch widens their reach)

- ✓ **`FilesGrpcService.ScanMediaFolders`** now authorizes a `SharedMount` source against the
  folder's `IsEnabled` flag and the acting user's group grants (fail closed when the resolver is
  missing or the user has no matching group).
- ✓ **`FilesGrpcService.CreateFolder`** delegates to `IFileService.CreateFolderAsync`; the fallback
  builds `MaterializedPath` from the parent's own path (no double parent) and rejects a duplicate
  sibling name.
- ✓ **`FilesGrpcService.MoveNode`/`RenameNode`** delegate to `IFileService.MoveAsync`/`RenameAsync`;
  the fallback rewrites descendant `MaterializedPath` values on a subtree move.
- ✓ **`FileService.ListVisibleAsync`** rejects `shared` scope with a `parentId` the caller owns
  (`ValidationException`); documented on `IFileService`.
- ✓ **`FileService`/`DownloadService`** (and `DefaultUserContentStore`) path containment checks use
  `IndexOf` on the resolved full path instead of `StartsWith`.

---

## 6. Suggested fix order

| # | Work | Priority |
| - | ---- | -------- |
| 1 | H1 surrogate infinite loop (both estimators) + tests | Must |
| 2 | H2 atomic confirmation + H7 mode re-check / propose reuse | Must |
| 3 | H3 hard-drop summary wipe | Must |
| 4 | H4 streaming context-limit recovery + `done_reason=length` split | Must |
| 5 | H5 streaming duplicate answer | Must |
| 6 | H6 output-guard credential regex + env markers | Must |
| 7 | §4.1 admin/audit/log fixes | Should |
| 8 | §4.2 context/tool/prompt-injection fixes | Should |
| 9 | §4.3 host/UI fixes | Should |
| 10 | §4.4 Files/cross-module fixes | Should |
| 11 | §5 nits + pre-existing (separate commits / follow-up) | Low |

Then: `dotnet build`, the AI/Core/Files test suites, and the **live admin chat flow** (plan D6) plus
the Part A warm-reload measurement still listed as pending in the plan.

---

## 7. Test gaps to close alongside the fixes

- `AiTokenEstimatorTests` / `AiToolExecutorTests`: emoji/surrogate truncation, budget 0/1, wrapped
  document continuation.
- `AiAdminToolsTests`: concurrent confirm/decline, mode-switch-before-confirm, reused tool-call id.
- `AiContextManagerTests`: `HardDrop` with nothing dropped, messages arriving during compaction,
  manual compaction on a single tool unit, tool-schema token projection.
- `AiChatServiceTests`: streaming context-limit and tool-limit paths, request trim splitting a
  tool pair, non-streaming partial-turn persistence and multiple confirmations.
- `OllamaClientTests`: `done_reason=length` recovery vs output truncation, timeout during stream,
  no raw provider line logged.
- `AiCompletionQueueTests`: cancelled-while-queued streaming reader completes; dispose/shutdown.
- `AiSettingsProviderTests`: cancellation propagation, empty config value → default, cross-field validation.
- `AiChatControllerContextTests` / `AiGrpcServiceAssertionTests`: confirm/decline auth + expiry,
  malformed GUIDs, `UpdateSettings`, SSE error frame.
- `FileToolsTests`: control chars in `files.read` continuation, wrapped-content truncation,
  metadata envelope containment, UTF-8 probe boundary.
- Core/Files: `permission="99"` rejected, `ListVisibleAsync` page-size clamp, REST upload cap,
  REST consent test (currently `NoConsent()` makes the REST file tests pass with no grant),
  SQL Server `HasPendingModelChanges()`, `CreateFolder` nested path, hostile-name log sanitization.
