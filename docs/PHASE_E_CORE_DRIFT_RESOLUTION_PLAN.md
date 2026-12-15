# Phase E core drift — findings and resolution plan

**Date:** 2026-12-15
**Core repo:** `DotNetCloud` branch `fix/improve-whiteboard` (`33355376`, `5bce7d55`)
**Reviewed against:** companion module repo `DotNetCloud-3rdPartyModules` branch
`fix/improve-whiteboard` (`fc9239d`), specifically
`docs/HANDOFF_CORE_PHASE_E_CAPABILITIES.md` (including the 2026-12-15 "Core implementation status"
section) and the addendum prompt covering missing / disabled / uninstalled / reinstalled
module-owned files.
**Status:** findings recorded; decisions recorded 2026-12-15; nothing fixed yet.

This review compared the DotNetCloud implementation against what the module repo expects from the
Phase E contract and the addendum. The core matches the contract in nearly all respects; the gaps
below are the exceptions.

## Decisions recorded (2026-12-15)

- **D2:** Option A — the module creates/removes matching Files `FileShare` rows on its attachment
  nodes alongside board shares.
- **D3:** Verify the multipart CSRF boundary, document it, and add proxy tests.
- **D6:** Enforce in core — reject a module-file create whose MIME is not declared in the module's
  manifest `fileHandlers`.
- **D8:** Allow `POST <hub>/negotiate` for read-only frame principals now (live read-only viewers);
  all other non-GET/HEAD requests stay 403, and the module must enforce read-only on hub methods.

---

## Summary

| ID  | Severity | Area                     | Finding                                                                                         | Where to fix                         |
| --- | -------- | ------------------------ | ----------------------------------------------------------------------------------------------- | ------------------------------------ |
| D1  | Medium   | Module file API          | `GetNodeInfoAsync` follow-up not implemented (no SDK/RPC/REST surface)                          | DotNetCloud (+ module after release) |
| D2  | Medium   | Shared-board attachments | Non-owner download authorization untested and currently denied; shared-board images break       | DotNetCloud (+ module after release) |
| D3  | Low      | Multipart CSRF           | Requested confirmation of the CSRF boundary for proxied multipart POSTs not recorded            | DotNetCloud docs/tests               |
| D4  | Medium   | Tests                    | Uninstall cleanup/retention branches untested; no reinstall matching/missing-data test          | DotNetCloud tests                    |
| D5  | Medium   | Module file idempotency  | Shared-folder create breaks `(owner, module, externalId)` idempotency and returns wrong error   | DotNetCloud                          |
| D6  | Low      | Contract validation      | `CreateModuleFile` does not verify the MIME is declared in the module manifest `fileHandlers`   | DotNetCloud                          |
| D7  | Low      | Docs                     | `MODULE_DEVELOPMENT.md` dangling-external-id wording disagrees with actual Files behaviour      | DotNetCloud docs                     |
| D8  | Info     | Read-only frames         | Proxy rejects all non-GET/HEAD for read-only/share principals, including SignalR negotiate POST | DotNetCloud                          |

Verified as matching (no action): manifest v2 `fileHandlers`/`embeds` schema, validation and strict
reader; module-owned node storage and download/copy refusal; rename/delete events; availability
resolver states; uninstall result fields (`moduleFileNodesRemoved` / `moduleFileNodesRetained`);
share-link RPC/REST/SDK surface, token hashing, expiry cap, rate limiting, audit, erasure and
uninstall revocation, `X-Dnc-Anonymous-Share` assertion and SDK validator; embed resolver and
`ModuleEmbed` component; direct-editing endpoint.

---

## D1 — `GetNodeInfoAsync` follow-up not implemented

**Severity:** Medium (the module still needs a caches-only workaround)

**Expected:** companion handoff ("Platform security follow-ups from the Whiteboard 0.4.2 review"):
add `GetNodeInfoAsync(nodeId)` over `IFileDirectory` (capability + `files:read` consent) so modules
can verify a node's `NodeType` directly.

**Actual:** No `GetNodeInfoAsync` anywhere in the module API surface:

- `src/SDK/DotNetCloud.Modules.Sdk/Api/IDncModuleApi.cs`, `DncModuleApiClient.cs`,
  `DncModuleRestClient.cs` — no method.
- `src/Core/DotNetCloud.Core.Grpc/Protos/module_api.proto` — no RPC.
- `src/Core/DotNetCloud.Core.Server/Services/ModuleFileAccessService.cs` — no method.
- `src/Core/DotNetCloud.Core.Server/Rest/ModuleRestApiService.cs` /
  `Extensions/ModuleRestEndpointExtensions.cs` — no route.

The core claim `IFileDirectory.GetFileInfoAsync(Guid userId, Guid fileNodeId)` exists (from an
earlier commit) and is implemented by `FileDirectoryService`, but it is not exposed over the module
API.

**Impact:** `AttachmentFolderCatalog` in Whiteboard (30-minute cache of folder ids seen in listings)
cannot be removed; folder-preference validation accepts only ids the module has just seen.

**Resolution (this repo):**

1. Core: add `GetFileInfoAsync` handling to `ModuleFileAccessService` (requires `IFileDirectory`
   capability — already mapped for `ListFiles`/`DownloadFile` — plus `files:read` consent).
2. Expose it on both transports and the SDK:
   - `module_api.proto`: `rpc GetFileInfo (GetFileInfoRequest) returns (GetFileInfoResponse)` with
     `node_id`; add `CapabilityCatalog` mapping to `IFileDirectory`.
   - `ModuleApiV1Service.GetFileInfo`, `ModuleRestApiService` + `ModuleRestEndpointExtensions`
     (`GET /internal/moduleapi/v1/files/{nodeId}`), plus request-response DTOs.
   - `IDncModuleApi.GetNodeInfoAsync(string nodeId)` returning `DncFileNode?`; implement in
     `DncModuleApiClient` + `DncModuleRestClient` + `InMemoryDncModuleApi`.
   - Return not-found for unknown / not-owned nodes (non-enumerating).
3. Tests:
   - Core: `GetNodeInfoAsync_WithoutFilesReadConsent_ThrowsConsentRequired`,
     `GetNodeInfoAsync_NodeNotOwned_ReturnsNull`.
   - Mapping test in `ModuleRpcCapabilityMappingTests`.
   - SDK: `DncModuleApiClient`/`DncModuleRestClient` round-trip and `InMemoryDncModuleApi`.
4. Module repo follow-up (outside this repo, after the platform release): replace
   `AttachmentFolderCatalog` lookup in `SavePreferencesAsync` with `GetNodeInfoAsync`, keep the
   missing-node/denied → `INVALID_FOLDER` mapping, replace the cache test, and update the handoff.

**Acceptance:** a module can call `GetNodeInfoAsync(folderId)` under `files:read` consent and check
`NodeType == "Folder"` without a prior listing; SDK and REST return the same node shape as
`ListFilesAsync`; no new capability is required.

---

## D2 — Shared-board attachment download authorization unresolved

**Severity:** Medium (functional break for non-owners; also a privacy boundary question)

**Expected:** companion handoff follow-up: "confirm and test in the platform that user B, a
viewer/editor on a board shared by user A, can download an attachment file node owned by A's Files
when the module calls `DownloadFileAsync` under B's assertion." The handoff records both branches:
core denies → shared images break (functional); core broadens module access → possible exposure
(privacy).

**Actual:** No test and no code change in the DotNetCloud branch. Code trace:

- `ModuleFileAccessService.OpenReadAsync` → `IFilesApiClient.OpenReadAsync` →
  `FilesGrpcService.DownloadFile` → `DownloadService.DownloadCurrentAsync` →
  `PermissionService.GetEffectivePermissionAsync`.
- `PermissionService` grants access only to the owner, an owning ancestor, or a matching
  `FileShare`/team/group share on the node or an ancestor.
- Whiteboard shares only the board; the attachment node lives in uploader A's Files with no
  `FileShare` row for B.

So B's call is denied. The `ForbiddenException` is not caught by `FilesGrpcService.DownloadFile`'s
`NotFoundException` / `InvalidOperationException` handlers, surfaces as an unhandled gRPC error and
`FilesGrpcApiClient.MapFailure` maps it to `FilesAccessStatus.Failed`.

**Impact:** shared-board images do not load for non-owners (functional). No privacy broadening has
occurred.

**Decision (2026-12-15): Option A — module creates/removes a matching Files `FileShare` row on its
attachment nodes alongside board shares.**

**Resolution:**

1. Core (this repo): expose the narrow files-sharing surface the module needs (for example extend
   `IFileWriter` or add a module files-sharing capability to create/remove a user/team/group share on
   a module-owned node, scoped to the acting user and module-owned attachment nodes only), with
   capability + consent gating and tests.
2. Module repo follow-up (after the core release): when a board share is created/revoked/expired,
   create/remove the corresponding Files share on that board's attachment nodes; cover erasure and
   uninstall cleanup; update the handoff with the exact call contract.
3. Add the platform test the handoff asks for (this repo):
   - `DownloadFileAsync_SharedBoardCollaborator_ReadsOwnerAttachment` (and/or the denial equivalent)
     in `ModuleFileAccessServiceTests` / `FilesGrpcServiceSecurityTests`, explicitly asserting the
     chosen behaviour.
   - Fix `FilesGrpcService.DownloadFile` to map `ForbiddenException` to `PermissionDenied` instead of
     an unhandled exception.

**Acceptance:** the chosen option is implemented and tested; Whiteboard's
`OpenAsync_SharedBoardAttachment_StreamsThroughCallerFilesApi` expectation matches the core answer;
the residual risk is recorded in the module repo's `docs/SECURITY_REVIEW_0.4.2.md` and the handoff.

---

## D3 — Multipart CSRF confirmation not recorded

**Severity:** Low (process/documentation)

**Expected:** companion handoff follow-up: confirm the core proxy's session cookie (`SameSite=Lax`)
and frame ticket header remain the CSRF boundary for proxied multipart POSTs.

**Actual:** Nothing in DotNetCloud docs or tests records this confirmation. The security remediation
only dropped `Access-Control-Allow-Credentials` and documented the CORS change.

**Decision (2026-12-15): verify the boundary, document it, and add proxy tests.**

**Resolution:**

1. Verify in the platform: proxied module requests from a frame carry the `dnc-frame-ticket` header
   (or the anonymous share assertion) and no cookie is forwarded; the core session cookie is
   `SameSite=Lax`; the proxy rejects cross-origin requests without a ticket.
2. Add a short note to `docs/modules/MODULE_SECURITY.md` (multipart section) and/or
   `docs/guides/MODULE_DEVELOPMENT.md`: the CSRF boundary for `.DisableAntiforgery()` module
   endpoints is the core proxy's frame-ticket/assertion requirement, not a module cookie.
3. Add a `ModuleAppProxyTests` case asserting a cookie-only POST without a ticket is rejected with
   401/403 and a ticket-bearing POST is accepted.

**Acceptance:** confirmation recorded in the platform module-security docs; Whiteboard's
`docs/SECURITY_REVIEW_0.4.2.md` F2 note can reference it.

---

## D4 — Required addendum tests missing

**Severity:** Medium (coverage gap against the addendum prompt)

**Expected (addendum §5):** tests for uninstall cleanup/retention, reinstall with matching vs
missing module data, missing/disabled module, plain scene JSON without the module, and non-enumerable
permission/404 rules.

**Actual:**

- `AdminModuleService.UninstallModuleAsync`'s new module-file / share-link blocks
  (`src/Core/DotNetCloud.Core.Server/Services/AdminModuleService.cs`, ~817–856) are untested:
  `AdminModuleServiceTests.CreateService` does not pass `moduleOwnedFiles` or `shareLinks`.
- `ModuleFileAvailabilityResolverTests` covers missing/disabled/enabled/handler-missing and plain
  file matching, but has no reinstall scenario.
- Covered elsewhere: `ModuleOwnedFileStoreTests` (count/remove), `ModuleShareLinkServiceTests`
  (`RevokeAllForModuleAsync` standalone), `FileServiceTests` (module file create/update,
  other-user/other-module rejection).

**Resolution:**

1. Add tests in `tests/DotNetCloud.Core.Server.Tests/Services/AdminModuleServiceTests.cs`, extending
   `CreateService` to accept the two optional services:
   - `UninstallModuleAsync_DestroyData_RemovesModuleFilesAndReportsCount`
     (`ModuleFileNodesRemoved` set, `ModuleOwnedFileStore.RemoveAsync` called).
   - `UninstallModuleAsync_KeepData_RetainsModuleFilesAndReportsCount`
     (`ModuleFileNodesRetained` set, `RemoveAsync` never called).
   - `UninstallModuleAsync_RevokesAnonymousShareLinks`.
   - `UninstallModuleAsync_ModuleFileCleanupFails_AbortsUninstall`.
2. Add reinstall tests in `ModuleFileAvailabilityResolverTests`:
   - `ResolveAsync_ReinstalledModuleWithMatchingHandler_ReturnsOpenUrl` (node created, module row
     removed/retained, re-added as Enabled + manifest recorded → Available with same externalId).
   - `ResolveAsync_ReinstalledModuleWithoutMatchingHandler_ReturnsHandlerUnavailable`.
   - Optionally `FileServiceTests` asserting a dangling external id node is still listed as
     `Available` and the module is the one that answers no-access (matches documented contract).
3. Follow `MethodName_Condition_ExpectedResult` naming; run the Core.Server, Files and Sdk test
   projects.

**Acceptance:** all five addendum test categories have at least one automated test; the suites stay
green.

---

## D5 — Shared-folder create breaks module-file idempotency

**Severity:** Medium (bug against the stated contract "idempotent per owner + module + external id")

**Location:** `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/FileService.cs`,
`CreateModuleFileAsync`.

**Problem:** the idempotency lookup runs with `ownerId = caller.UserId`, but when `dto.ParentId` is
set the node is created with `ownerId = parent.OwnerId`. For a write collaborator creating a module
file in someone else's shared folder, a retry does not find the existing node (different `OwnerId`),
then hits the unique index `uq_file_nodes_owner_module_external_active`
(`OwnerId, ModuleId, ExternalId`) and throws
`ValidationException("A file named '…' already exists in this location.")` instead of returning the
existing node.

**Resolution:**

1. Resolve the parent (and its effective owner) before the idempotency lookup, then check
   `OwnerId == effectiveOwnerId && ModuleId == moduleId && ExternalId == externalId`; still verify
   the caller has write permission on the parent.
2. Add tests in `tests/DotNetCloud.Modules.Files.Tests/Services/FileServiceTests.cs`:
   - `CreateModuleFileAsync_SharedFolderRetry_ReturnsExistingNode` (collaborator calls twice →
     same node id, no exception).
   - `CreateModuleFileAsync_SameExternalIdDifferentOwner_CreatesSeparateNodes` (ensure the unique
     index scope is preserved).
3. Verify the SQL Server unique-index filter (`"IsDeleted" = false AND ...`) still matches the
   generated migration.

**Acceptance:** repeated create in a shared folder returns the stable node; no false name-conflict
error; both provider migrations unchanged.

---

## D6 — `CreateModuleFile` accepts a MIME not declared in the manifest

**Severity:** Low (needs a decision)

**Actual:** `ModuleFileAccessService.CreateModuleFileAsync` sanitizes `contentType` and forwards it;
nothing checks the module's manifest `fileHandlers` declares that MIME. A node created with an
undeclared MIME immediately resolves as `HandlerUnavailable`.

**Decision (2026-12-15): enforce in core.**

**Resolution:** in `ModuleFileAccessService.CreateModuleFileAsync`, look up the module manifest via
`IModuleManifestRegistry` and require a matching `fileHandlers` entry (same MIME comparison as
`ModuleFileAvailabilityResolver`); reject with `FailedPrecondition` otherwise. Document the rule in
`docs/guides/MODULE_DEVELOPMENT.md`.

**Tests:** `CreateModuleFileAsync_UndeclaredMime_IsRejected`.

**Acceptance:** decision recorded; test and doc added.

---

## D7 — Dangling-external-id documentation drift

**Severity:** Low (docs)

**Actual:** `docs/guides/MODULE_DEVELOPMENT.md` says a reinstall with a fresh empty module database
"leaves dangling ids that the module must treat as not found / no access (the node becomes
unavailable again on lookup)". In practice `ModuleFileAvailabilityResolver` only checks the module's
InstalledModules status, running state and manifest handler; it cannot know whether the external
record exists. Once the module is enabled with a matching handler, Files shows the node as
`Available` and offers Open; the module's UI must render the no-access state.

**Resolution:** rewrite that sentence in `docs/guides/MODULE_DEVELOPMENT.md` (and mirror it in
`src/Modules/Files/README.md` if needed) to state the actual split: Files availability is
module/handler state only; record existence is enforced by the module and must answer 404/no-access.

**Acceptance:** wording matches `ModuleFileAvailabilityResolver` and the module repo handoff.

---

## D8 — Read-only frame enforcement blocks SignalR negotiate

**Severity:** Info (behavioural consequence of the security remediation)

**Actual:** `ModuleAppProxy.IsReadOnlyFramePrincipal` / `IsReadOnlyFrameMethod` reject every method
except GET/HEAD for read-scoped embed tickets and anonymous share viewers. That includes
`POST hubs/<hub>/negotiate`, so a read-only embed or share viewer cannot open a SignalR connection
at all (snapshot/REST only).

**Decision (2026-12-15): allow `POST <hub>/negotiate` for read-only frame principals now (live
read-only viewers); all other non-GET/HEAD requests remain 403.**

**Resolution:**

1. In `ModuleAppProxy`, extend the read-only method check so a read-only principal (read-scoped
   ticket or share viewer) may pass `POST` only for a hub negotiate path (for example a path ending
   in `/negotiate` under the module's declared hub routes); every other non-GET/HEAD stays 403.
   Negotiate itself issues connection info only and does not mutate module state.
2. Document in `docs/guides/MODULE_DEVELOPMENT.md` (embedded viewer / share frame sections) and
   `docs/modules/MODULE_UI_HOSTING.md` that the proxy cannot inspect WebSocket frames, so the module
   must reject every state-changing hub method for `ui-read` / anonymous-share principals and must
   cap/rate-limit read-only viewer connections.
3. Add proxy tests:
   - `IsReadOnlyFrameMethod_HubNegotiatePost_IsAllowed` / `IsReadOnlyFrameMethod_OtherPost_IsDenied`
   - share-viewer or read-scope embed negotiate POST passes, while a module write POST is still 403.
4. Module repo follow-up: the handoff's "read-only snapshot viewer first; live read-only viewer
   sockets second" sequencing changes — live read-only viewer sockets are now part of the read-only
   contract (module must enforce read-only inside the hub).

**Acceptance:** proxy allows negotiate POST for read-only principals, still blocks other writes,
tests and docs updated, module handoff updated.

---

## Suggested order (platform repo)

1. **D5** — bug fix + tests (small, self-contained).
2. **D4** — add the missing uninstall/reinstall tests.
3. **D6 (enforce), D7 (docs), D8 (negotiate POST + tests/docs), D3 (verify + docs + proxy tests)**.
4. **D1** — `GetNodeInfoAsync` surface across core/SDK/REST with tests.
5. **D2 (Option A)** — add the narrow files-sharing capability surface in core with tests; the
   module-side sharing of attachment nodes lands in the module repo after the release.

Module-side follow-ups after the platform release are tracked in this repo's companion handoff
(`DotNetCloud-3rdPartyModules/docs/HANDOFF_CORE_PHASE_E_CAPABILITIES.md`):
`AttachmentFolderCatalog` removal (D1), attachment node share sync (D2), and read-only hub
enforcement (D8). Do not put machine names, host paths or deployment-specific identifiers in commits
or branches.

## Verification

- Run the affected test projects: `DotNetCloud.Core.Server.Tests`,
  `DotNetCloud.Modules.Files.Tests`, `DotNetCloud.Modules.Sdk.Tests`.
- Build core + SDK; confirm PostgreSQL and SQL Server migrations still match (index filter
  unchanged).
- Update `docs/IMPLEMENTATION_CHECKLIST.md` / `docs/MASTER_PROJECT_PLAN.md` "Recent feature" notes
  and the module repo handoff with the outcome of D1–D8 and the commit hashes.
