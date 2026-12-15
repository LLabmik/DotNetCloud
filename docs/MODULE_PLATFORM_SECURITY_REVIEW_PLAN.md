# Security Review & Remediation Plan — Phase E Module Platform

**Branch:** `fix/improve-whiteboard` (commit `5bce7d55`)
**Reviewed against:** `main` (`a3695a97`) — 104 files, ~14,989 insertions
**Review date:** 2026-12-15
**Status:** Review complete — remediation not started (no code changed)

---

## 1. Scope

Security review of the Phase E module platform integration branch:

- Core-issued anonymous share links (`ModuleShareLinkService`, `ModuleShareLinkRateLimiter`, `ModuleShareLink` entity/migrations)
- Core-signed anonymous-share assertions (`ModuleAnonymousShareAssertion`, `ModuleAssertionKeyRing`, SDK `AnonymousShareValidator`)
- Module frame tickets for user sessions, read-only embeds, direct editing and anonymous shares (`ModuleFrameTicketService`, `ModuleAppProxy`)
- Module app proxy CORS / response-header policy and anonymous static-asset exemption
- Module-owned Files nodes (`FileService`, `FilesGrpcService`, `ModuleOwnedFileStore`, availability resolvers)
- New module API surface (`ModuleApiV1Service`, `ModuleRestApiService`, `/internal/moduleapi/v1` routes, `module_api.proto`, `CapabilityCatalog`)
- Manifest v2 `fileHandlers` / `embeds` validation (`ModuleManifestLoader`, `ModuleTemplatePath`, SDK `ModuleManifestReader`)
- Template-path expansion, embed/direct-editing resolvers, public-share / embed Blazor pages
- Module UI bridge (`dncModuleBridge.js`, `module-app-host.js`) and public iframes

---

## 2. Findings summary

| ID   | Severity | Area                           | Finding                                                                        |
| ---- | -------- | ------------------------------ | ------------------------------------------------------------------------------ |
| F-1  | High     | Logging / CodeQL               | Account identifiers logged as `{UserId}` in new log statements                 |
| F-2  | Medium   | Anonymous share lifecycle      | Revoked/rotated share stays viewable via an issued frame ticket (≤15 min)      |
| F-3  | Medium   | CORS                           | `Access-Control-Allow-Origin: null` + `Access-Control-Allow-Credentials: true` |
| F-4  | Medium   | Read-only embed scope          | `read` ticket scope is advisory; proxy does not restrict writes                |
| F-5  | Low      | Share-link rate limiting       | No limiter on token resolution; per-share bucket shared by all viewers         |
| F-6  | Low      | Share frame ticket validation  | `TryValidateShare` does not constrain `scope` to `viewer`                      |
| F-7  | Low      | Proxy header handling          | Client-supplied `X-Forwarded-*` not cleared before core values added           |
| F-8  | Low      | Anonymous share creation trust | Core trusts module's resource authorization; no share consent scope            |
| F-9  | Info     | Module events                  | File events carry acting user id to subscribed modules                         |
| F-10 | Info     | Consistency                    | Share viewer session does not apply `RequiredModules.IsRequired` check         |
| F-11 | —        | Verified controls              | Controls reviewed and found sound (see §4)                                     |

Legend: ✓ completed · ☐ pending

---

## 3. Findings & remediation plan

### F-1 (High) — Account identifiers logged in new log statements

**Rule violated:** `.github/instructions/csharp-security-static-analysis.instructions.md` §2
(`cs/exposure-of-sensitive-information` — `LogSanitizer.Sanitize` does not clear account identifiers; the
value must not reach the log).

**Evidence (added in this branch):**

- `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/FileService.cs`
  - `CreateModuleFileAsync`: `_logger.LogInformation("Module file node {NodeId} created for module {ModuleId} by {UserId}", node.Id, moduleId, caller.UserId);`
- `src/Core/DotNetCloud.Core.Server/Grpc/Clients/FilesGrpcApiClient.cs`
  - `CreateModuleFileAsync` catch: `_logger.LogError(ex, "Failed to create a module file node for {UserId}", ownerId);`
  - `UpdateModuleFileAsync` catch: `_logger.LogError(ex, "Failed to update a module file node for {UserId}", ownerId);`

**Also pre-existing in the same files (same rule, will keep triggering scans):**
`ListChildrenAsync`, `ListMediaFoldersAsync`, `GetMediaFolderAsync`, `OpenReadAsync`, `UploadFileAsync`,
`DeleteNodeAsync`, `CreateFolderAsync`, and the default-content provisioning logs in
`FilesGrpcApiClient.cs` all pass `ownerId`/`userId` as `{UserId}`. `FilesGrpcService.CreateFolder`
also logs the caller-supplied folder `Name` without `LogSanitizer.Sanitize`.

**Risk:** Account/tenant identifiers written to application logs — CodeQL
`cs/exposure-of-sensitive-information` / `cs/cleartext-storage-of-sensitive-information` alerts and a
data-minimisation / GDPR concern.

**Remediation:**

- ☐ Remove `{UserId}` / account-id arguments from the new log messages. Log the node id, module id and
  outcome only (e.g. `"Failed to create a module file node for module {ModuleId}"` with
  `LogSanitizer.Sanitize(moduleId)`).
- ☐ While in the file, remove account ids from the pre-existing `FilesGrpcApiClient` catch logs so the
  class of alert stops recurring.
- ☐ Wrap the module-supplied `folder.Name` in `FilesGrpcService.CreateFolder` with
  `LogSanitizer.Sanitize(...)` (or remove it from the log).
- ☐ Grep the full branch diff for `_logger.Log*` with `UserId|OwnerId|AccountId|Email` and confirm clean.
- ☐ Add/verify a regression test where logging output is captured and asserted not to contain the
  account id (follow `MethodName_Condition_ExpectedResult`).

---

### F-2 (Medium) — Revoked/rotated share remains viewable through an already-issued frame ticket

**Locations:**

- `src/Core/DotNetCloud.Core.Server/Proxy/ModuleFrameTicketService.cs` — `IssueShare`, `TryValidateShare`
- `src/Core/DotNetCloud.Core.Server/Proxy/ModuleAppProxy.cs` — `TryAdoptFrameTicketAsync`

**Description:** `ModuleShareLinkService.CreateViewerSessionAsync` mints a share frame ticket with a
15-minute lifetime (capped by the share's own expiry at issuance). `TryValidateShare` verifies only
the protected payload's signature, audience and `exp` timestamp. Nothing in the proxy re-checks the
`ModuleShareLinks` row. Consequently:

- `RevokeAnonymousShare` (and `ModuleShareLinkService.RevokeAsync`) does not cut off a viewer whose
  `/s/{token}` page was already loaded — access continues until the ticket expires (up to 15 minutes).
- `RotateAnonymousShare` has the same window.
- Module uninstall calls `RevokeAllForModuleAsync`, but an in-flight frame keeps its anonymous
  assertion minted from the still-valid ticket (the module is stopped on uninstall, so impact is
  limited there; the user-revocation case is the real gap).
- Share _expiry_ itself is honoured (ticket exp is capped to the share expiry at issuance).

**Risk:** User revokes a public link expecting immediate cutoff but content stays readable for up to
15 minutes. Rotated token's old viewer session stays alive the same way.

**Remediation:**

- ☐ On share-ticket adoption, revalidate that the share link is still active (`RevokedAtUtc == null`,
  `ExpiresAtUtc == null || > now`, and token `Rotation` matches if rotation is recorded in the ticket).
  Use a short-TTL positive/negative cache keyed by share id (mirror `IsFrameUserActiveAsync`'s
  1-minute pattern) or a tiny indexed query per request.
- ☐ Include `Rotation` (or the link's `IssuedAtUtc`/token hash prefix) in `IssueShare` payload so a
  rotated link invalidates old tickets immediately.
- ☐ Add unit tests:
  - `TryAdoptFrameTicket_RevokedShare_IsRejected`
  - `TryAdoptFrameTicket_RotatedShare_IsRejected`
  - `TryAdoptFrameTicket_ExpiredShare_IsRejected`
  - `TryAdoptFrameTicket_ActiveShare_IsAdopted`

---

### F-3 (Medium) — `Access-Control-Allow-Origin: null` combined with `Access-Control-Allow-Credentials: true`

**Locations:** `src/Core/DotNetCloud.Core.Server/Proxy/ModuleAppProxy.cs` —
`ModuleAppResponsePolicy.ApplyCors`, `ApplyPreflight` (and the `IHeaderDictionary` overload).

**Description:** Every module app response and preflight advertises:

```
Access-Control-Allow-Origin: null
Access-Control-Allow-Credentials: true
```

`Origin: null` is produced by any sandboxed iframe without `allow-same-origin`, `data:` URLs and
sandboxed documents on _any_ site. Allowlisting `null` with credentials is a documented CORS
anti-pattern (OWASP CORS misconfiguration) and a recurring scanner finding.

**Current mitigations:** the identity cookie is `SameSite=Lax`
(`AuthServiceExtensions`), and the sandboxed module frame authenticates with the `dnc-frame-ticket`
header, not cookies. Those reduce exploitability but don't remove the misconfiguration.

**Remediation:**

- ☐ Drop `Access-Control-Allow-Credentials: true` from module app responses and preflights. The
  sandboxed frame sends the ticket as the `dnc-frame-ticket` request header (already in
  `PreflightAllowedHeaders`), which does not require credentialed CORS mode; same-origin cookie
  requests are not CORS at all.
- ☐ Verify the signed-in Blazor shell / widget host does not depend on credentialed cross-origin reads
  from an opaque-origin frame; update `dncModuleBridge.js` comments if needed.
- ☐ Remove the "same-site, so that cookie travels" claim from the `ApplyCors` remarks once corrected.
- ☐ Add a header-policy test asserting `Access-Control-Allow-Credentials` is absent/false and
  `Access-Control-Allow-Origin` is `null` only for frame/ticket responses.

---

### F-4 (Medium) — Read-only embed scope is advisory; the proxy does not restrict writes

**Locations:**

- `src/Core/DotNetCloud.Core.Server/Proxy/ModuleFrameTicketService.cs` — `IssueScoped(..., ModuleFrameScopes.Read)`
- `src/Core/DotNetCloud.Core.Server/Proxy/ModuleAppProxy.cs` — `TransformRequestAsync` (mints `ui-read` operation), `ModuleEmbed.razor.cs` (`readOnly` handshake)

**Description:** A read-only embed gets a `read`-scoped ticket, and the proxy mints a user assertion
with operation `ui-read`. However, the proxy still forwards `POST`/`PUT`/`PATCH`/`DELETE` requests
with that assertion, and core capability enforcement doesn't inspect the assertion's operation
(operations are for the module to interpret). Enforcement therefore depends entirely on the module
checking the assertion's operation and the `data-readonly` attribute in the bridge.

**Risk:** A module that ignores `ui-read` inverts its read-only embed guarantee; any compromised
module UI can also send writes over a read-only ticket.

**Remediation:**

- ☐ Enforce at the proxy: when the adopted frame ticket scope is `read`, reject non-`GET`/`HEAD`
  (and `OPTIONS` preflight) requests to the module app route with `403`, unless the module's SDK
  contract explicitly needs POST-for-reads. Decide the allowed method set and document it.
- ☐ Verify `docs/guides/MODULE_DEVELOPMENT.md` states the module-side contract: reject writes and hub
  subscriptions when the assertion operation is `ui-read` / no user assertion, and check the
  anonymous-share assertion's `resourceId` for every record.
- ☐ Tests: read-scoped ticket + `POST` to `/apps/{module}/...` → rejected; `GET` → forwarded;
  `ui`-scoped ticket + `POST` → forwarded.

---

### F-5 (Low) — Share-link token resolution is unthrottled and the per-share bucket is shared

**Locations:** `src/Core/DotNetCloud.Core.Server/Services/ModuleShareLinkRateLimiter.cs`,
`ModuleShareLinkService.CreateViewerSessionAsync`, `ModuleAppProxy.HandleAsync`

**Description:** The limiter's remarks say a separate bucket is used for token resolution attempts,
but `ValidateAsync` runs an unthrottled `ModuleShareLinks` lookup per `/s/{token}` request; the
limiter only applies after the token has been validated (`share:{ShareId}`). A 256-bit random token
is not guessable, but anonymous requests can drive database lookups. Also, because the bucket is
keyed only by share id, one flooding client can exhaust it and deny access to legitimate viewers of
that share.

**Remediation:**

- ☐ Apply a pre-validation limiter to the public `/s/{token}` resolution path (client-IP-partitioned
  and/or a global bucket) reusing `RateLimitingOptions.PublicSharePermitLimit`.
- ☐ Consider separating the "viewer request" bucket (`share:{id}`) from the "token resolution" bucket
  and/or adding a per-IP dimension so one client cannot starve other viewers of a share.
- ☐ Tests: flooding an invalid token returns 429/limited before DB lookup; rate-limited valid token
  returns a generic unavailable page (no token existence oracle).

---

### F-6 (Low) — `TryValidateShare` does not enforce `scope == "viewer"`

**Location:** `ModuleFrameTicketService.TryValidateShare`.

**Description:** The protected JSON's `scp` is accepted as any non-empty string. Only
`ModuleShareLinkService.IssueShare` mints it today and `ValidateAsync` restricts the DB scope to
`viewer`, but the proxy/assertion path should fail closed if the payload ever carries another scope.

**Remediation:**

- ☐ Assert `string.Equals(scope, ModuleShareScopes.Viewer, StringComparison.OrdinalIgnoreCase)` in
  `TryValidateShare` (and before minting the anonymous assertion in `ModuleAppProxyTransformer`).
- ☐ Test: share ticket minted with a non-viewer scope is rejected by `TryValidateShare`.

---

### F-7 (Low) — Client-supplied `X-Forwarded-*` headers are not cleared before core values are added

**Location:** `ModuleAppProxyTransformer.TransformRequestAsync`.

**Description:** `TryAddWithoutValidation("X-Forwarded-Proto", "https")` and `X-Forwarded-Host` append
to whatever the browser sent, producing multiple values that a module could misread. The stripped
list does not include `X-Forwarded-Proto`/`Host`/`For`.

**Remediation:**

- ☐ Remove `X-Forwarded-Proto`, `X-Forwarded-Host` (and any client `X-Forwarded-For` if not trusted)
  before adding the core-set values, or add them to `StrippedRequestHeaders`.
- ☐ Test: request with client-supplied `X-Forwarded-Host: evil` forwards exactly one core value.

---

### F-8 (Low) — Anonymous share creation relies on module-side resource authorization

**Locations:** `ModuleApiV1Service.CreateAnonymousShare`,
`ModuleShareLinkService.CreateAsync` (`createdByUserId` from the verified user assertion)

**Description:** The core enforces a verified acting user, the authenticated module id and the
`IModuleShareLinks` capability grant, then trusts the module that the user may share `resourceId`.
The core cannot verify that itself (the resource belongs to the module). A buggy or compromised module
with the grant could publish a public link for any resource id it chooses, attributed to any user who
visits it. Links may also be created without an expiry (`expiresAt = null`).

**Recommendation (decision needed):**

- ☐ Document the trust boundary in `docs/guides/MODULE_DEVELOPMENT.md`: the module must only call
  `CreateAnonymousShare` after its own authorization check for `(actingUserId, resourceId)`.
- ☐ Consider a per-user consent scope for share creation (e.g. `shares:create`) so the user approves
  public publishing, or require a manifest declaration that the module supports anonymous sharing.
- ☐ Consider a configured default expiry (share links currently default to non-expiring; the 365-day
  max lifetime is a good cap).
- ☐ Add tests: `CreateAnonymousShare` without an acting user → Unauthenticated; without the
  `IModuleShareLinks` grant → PermissionDenied; cross-module revoke/rotate → not found; audit row
  written.

---

### F-9 (Info) — Module file events carry the acting user id

**Location:** `src/Core/DotNetCloud.Core/Events/ModuleFileEvents.cs` —
`ModuleFileRenamedEvent.RenamedByUserId`, `ModuleFileDeletedEvent.DeletedByUserId`.

**Description:** Events published on the core event bus may be delivered to modules that declare a
subscription. Carrying the acting account id widens what a module can observe compared to the
node/external/module ids. If subscription authorization already restricts event delivery to declared
subscribers (manifest `events.subscribes`), this is acceptable; otherwise consider dropping the user
id from the event or documenting the exposure.

**Remediation:**

- ☐ Confirm event-bus subscription enforcement restricts delivery to declared subscribers.
- ☐ If not required by any consumer, drop `RenamedByUserId`/`DeletedByUserId` from the event payloads
  (the module has the acting user assertion for the originating call anyway, where applicable).

---

### F-10 (Info) — Share viewer session does not apply the `RequiredModules` check

**Location:** `ModuleShareLinkService.CreateViewerSessionAsync`.

**Description:** `ModuleAppProxy.HandleAsync` rejects `RequiredModules.IsRequired(moduleId)` with 404,
but `CreateViewerSessionAsync` does not. The frame just fails at the proxy, but the page renders a
broken frame instead of a clean unavailable state.

**Remediation:**

- ☐ Return `null` when `RequiredModules.IsRequired(claims.ModuleId)` for consistency.

---

## 4. Controls reviewed and found sound

- ☐ **Anonymous share tokens:** 32 random bytes, base64url; only the lower-case SHA-256 hex hash is
  stored; unique index on `TokenHash`; malformed-token pre-check (length 40–64, charset) before DB;
  distinct expired/revoked lookup; scope forced to `viewer`; 365-day max lifetime.
- ☐ **Share assertion:** ECDSA P-256, core holds private key, modules get public SPKI via environment;
  audience-bound, `scope` forced to `viewer`, expiry checked, no user identity/capabilities; payload
  is signature-verified before deserialization; separate key from user assertions.
- ☐ **Frame tickets:** separate DataProtection purposes for user tickets vs share tickets; module id
  re-checked against the route; ticket stripped from the proxied query and header list; ticket never
  forwarded to the module; user ticket re-checks account active state (1-minute cache).
- ☐ **Proxy boundary:** strips `Cookie`, `Authorization`, module identity/assertion headers, frame
  ticket; strips module `Set-Cookie`/CSP/X-Frame-Options and replaces with core policy; response size
  cap; routing constrained to reverse-DNS module ids; static-asset exemption limited to an extension
  allowlist and GET/HEAD.
- ☐ **Template paths:** `ModuleTemplatePath.IsValidTemplate` rejects scheme/`//`/backslash/query/
  fragment/whitespace/control/`.`/`..`, allows at most one placeholder, max 2048 chars; expansion
  URL-escapes the resource id (`Uri.EscapeDataString`), so escaped values can't form path segments or
  re-trigger placeholder replacement.
- ☐ **Manifest v2 validation:** `fileHandlers`/`embeds` required to be v2; bounded counts; MIME shape;
  extension allowlist rules; handler `moduleId` must equal manifest id; embed id/match charset and
  uniqueness; `DefaultHeight` bounds.
- ☐ **Module-owned Files nodes:** idempotent by `(owner, module, externalId)`; `UpdateModuleFile`
  requires `node.ModuleId == dto.ModuleId` plus user permission check; module-owning writes require
  `files:write` consent; capability catalog maps `CreateModuleFile`/`UpdateModuleFile` to
  `IFileWriter` and the three anonymous-share RPCs to `IModuleShareLinks` (restricted tier).
- ☐ **Capability catalog:** new RPCs are explicitly mapped (no unmapped module-facing RPCs);
  `IFileDirectory`/`IFileWriter`/`IModuleShareLinks` are restricted (require grant); unknown RPCs are
  denied.
- ☐ **REST facade:** every `/internal/moduleapi/v1` route executes through the same
  Authentication → CallerContext → RateLimit → Access interceptor chain as gRPC; consent-shortfall
  scopes returned via header + body; errors mapped to stable codes.
- ☐ **Files gRPC:** `ValidateAuthenticatedCaller` requires an authenticated principal whose claim
  equals the requested user id; `DownloadFile` rejects non-current version streaming; module-file RPCs
  enforce the same identity check.
- ☐ **Blazor rendering:** public share and embed iframes use
  `sandbox="allow-scripts allow-forms allow-modals"` (no `allow-same-origin`, no top navigation), and
  `referrerpolicy="no-referrer"`; `ModuleEmbed` reuses the shared host bridge.
- ☐ **Bridge posture:** `postMessage` host verifies `event.source === frame.contentWindow`, uses a
  from-frame type allowlist and size caps; `openExternal` re-validated by `ModuleAppUrls.IsAllowedExternalUrl`;
  bridge strips the ticket from the address bar after reading and re-attaches it only to frame-local
  requests.
- ☐ **Lifecycle:** user erasure revokes that user's anonymous module share links; module uninstall
  revokes the module's share links and reconciles module-owned Files nodes according to
  `DestroyData`.

---

## 5. Test gaps to close

- ☐ `ModuleTemplatePath` hostile-input tests (`../`, `//evil`, `https://`, `\`, `?`, `#`, duplicate
  placeholders, unknown placeholder, whitespace/control, over-length template, escaped resource id).
- ☐ Share frame ticket after revocation/rotation/expiry (F-2) and non-viewer scope (F-6).
- ☐ Proxy write-method rejection for read-scoped tickets (F-4); forwarded-header sanitization (F-7);
  CORS credential header assertion (F-3).
- ☐ Anonymous-share API enforcement: missing acting user, missing `IModuleShareLinks` grant,
  cross-module revoke/rotate, token never returned except on create/rotate (F-8).
- ☐ Files module-file ownership matrix: same module + owner OK; other module → rejected; other user →
  rejected; non-module node → rejected; shared-write collaborator path.
- ☐ Log-output regression tests confirming account ids are not emitted (F-1).

---

## 6. Execution order

1. ☐ **F-1** (logging) — smallest diff, clears the CodeQL rule that recurs; do first.
2. ☐ **F-2 + F-6** (share ticket revoke/scope) — one code path, adds validation plus tests.
3. ☐ **F-3** (CORS credentials) — verify shell/bridge dependency, then remove credentials claim.
4. ☐ **F-4** (read-scope method enforcement) — requires deciding allowed methods; document module
   contract alongside.
5. ☐ **F-5, F-7, F-10** (rate limiting, forwarded headers, required-module check) — small hardening.
6. ☐ **F-8 / F-9** — design decisions with the maintainer (consent scope? default expiry? event
   payload).
7. ☐ Close test gaps in §5; run `dotnet build` and `dotnet test` (affected test projects) before
   committing — per repo rule #1, nothing is committed without explicit approval.

---

## 7. Open decisions

- ☐ F-4: Should the proxy block all non-GET/HEAD requests on read-scoped frame tickets, or rely on
  module-side enforcement (some modules use POST for reads)?
- ☐ F-8: Add a per-user consent scope for anonymous share creation and/or a default share expiry?
- ☐ F-9: Are `RenamedByUserId`/`DeletedByUserId` on module file events needed by consumers?
