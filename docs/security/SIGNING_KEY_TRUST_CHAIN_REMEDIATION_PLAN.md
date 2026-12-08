# Signing-key trust chain — remediation plan

**Date:** 2026-12-08
**Derived from:** `docs/security/SIGNING_KEY_TRUST_CHAIN_REVIEW.md` (findings S-1…S-16, §9 decision)
**Scope:** `DotNetCloud` (client verification) and `DotNetCloud.ModuleStore` (registry, validators, CI, docs)
**Deployment model:** one store (plus mirrors) serving many independent instances (§2.1 of the review)
**Status:** implemented 2026-12-08. Every workstream is merged in the repository that owns it and the chain
has been exercised against the live store — see [§7a](#7a-implementation-status-2026-12-08) for the
per-workstream commits and the evidence. The one item still open is the core self-update chain (WS-K,
`GitHubUpdateService`/updater), which was out of scope for both repos.

---

## 1. Goal and invariants

Close the findings without weakening the properties the chain already has:

- **The pin is the root.** No registry, index or package content may ever add a trusted key.
- **Fail closed.** Unverifiable input is refused, never downgraded silently.
- **Revocation wins.** Over pins, over catalogue entries, over validity windows.
- **No wire-format change.** Every fix must work with the current `schemaVersion: 1` documents; new
  clients must accept today's registry, and today's clients must keep working with the new one.
- **Fleet rollout is part of the design.** A change that needs every operator to edit configuration on
  the same day is not a fix (review §2.1).
- **The store private key never leaves the signing pipeline** — no app, database row or request path needs
  it. (If the deferred dedicated-signer option in D9 is ever adopted, the key may live in that
  purpose-limited process and nowhere else; it still never enters the web app.)
- **Every change lands on a fix branch in the repository that owns it, merged by PR.** No direct
  commits to `main` in either repo, and no cross-repo commit bundles.

---

## 2. Decisions

### 2.1 Decided (2026-12-08)

| #   | Decision                                                      | Outcome                                                                                                                                                                                                                                                                                                                                                                     |
| --- | ------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| D1a | Human authority to revoke a key                               | **Decided:** an Administrator may revoke any key; a Publisher may revoke only the keys of its own publisher.                                                                                                                                                                                                                                                                |
| D1b | Client rule for accepting a revocation of a _store_ key (S-2) | **Approved:** accept it only from a registry signed by a **different** pinned key id (self-revocation cannot be proven); registry unavailable ⇒ behaviour unchanged. Implementation and operator procedure: §2.4.                                                                                                                                                           |
| D2  | Freshness policy (S-4)                                        | **Approved:** `Modules:Store:MinCatalogueGeneratedAt` (nullable, default null = today's behaviour) and `Modules:Store:MaxRegistryStaleAge` (24 h); persist `generatedAt` in the cache state file.                                                                                                                                                                           |
| D3  | Meaning of `verified` (S-13/§9)                               | **Approved:** keep it self-service (DNS/GitHub proof); administrator sign-off is a separate future control.                                                                                                                                                                                                                                                                 |
| D4  | Restore policy (S-15)                                         | **Approved:** restored store-tier modules start `Unverified`/`RestartPending` until re-verified.                                                                                                                                                                                                                                                                            |
| D5  | History rewrite for S-16                                      | **Approved:** do not rewrite history; scrub the current text and rotate operational references.                                                                                                                                                                                                                                                                             |
| D6  | Install receipt content (S-14)                                | **Approved:** keep the signed `.dncpkg` + `.sig` beside the install; rollback re-runs the normal verifier.                                                                                                                                                                                                                                                                  |
| D7  | Publisher adding a **new** key                                | **Approved:** two-person. A Publisher may revoke its own keys, but a new key requires Administrator approval before it can be published.                                                                                                                                                                                                                                    |
| D8  | How a change reaches the signed registry                      | **Decided:** database-driven. A revocation (authorized per D1a) or an approved key addition is recorded in the database; a publication pipeline exports the registry, validates it and signs/publishes it automatically. **No publisher-side git, CLI or PR.** See §2.2 and WS-M.                                                                                           |
| D9  | Generation/signing cadence                                    | **Decided:** **per database change, not per client request.** The doc+`.sig` pair is generated deterministically for the change (`generatedAt` = change time, never backwards) and served from a versioned cache. Mechanism: the automated signing workflow; a dedicated signer stays a deferred alternative (§2.5).                                                        |
| D10 | Bot commit identity                                           | **Approved:** `dotnetcloud-store-bot <store-bot@noreply.dotnetcloud.net>`. The address is commit metadata only — no mailbox, no catch-all required. Verified: no store or Gitea code path mails a commit author (all mail targets registered account emails). Update `git config user.email` in `build-index.yml` (`:44`, `:132`) and `publish-module.yml` (`:51`, `:212`). |
| D11 | Role set and scope                                            | **Approved:** `Administrator`, `Publisher`, `Reviewer`, `Auditor`, plus per-publisher `Owner`/`Maintainer`. `Maintainer` is adopted now (WS-L); the **full reviewer and auditor workflows are in scope** as WS-N (release step 7) — not deferred.                                                                                                                           |

### 2.2 D8 — scope note and accepted consequences

"Database-based, no code changes or PR" is read here as: the _publisher_ never edits git or runs the CLI;
the store app records the change and a server-side pipeline publishes it. Implementing that still
requires application and pipeline work (WS-M) — it cannot be a database-only change, because instances
trust only what is in the signed `publishers.json`. If the intent was different (for example signing
inside the app with a key held by the service), say so before WS-M starts.

Consequences accepted with D8:

- **The app's authorization layer becomes a fleet-wide trust boundary.** Previously an approved-key change
  required a repository commit; now an app/administrator compromise can cause one. Mitigations: server-side
  role checks (WS-L), Administrator approval for new keys (D7), audit records, and the signer re-validating
  every exported document against the same rules (WS-M).
- **The publication dispatch is a publication authority** — WS-K item 1 must land before WS-M relies on it.
- **Git history becomes bot commits.** It remains the reviewable audit trail, but no human writes the file.
- **A recorded change is not fleet-effective until published.** The UI must show
  `recorded → publishing → published | failed`, and a failed _revocation_ publication must alert.
- **The private signing key still never enters the web app.** It stays in the signing pipeline.

### 2.3 Role model (direction)

Two roles carry the trust-chain controls — **Administrator** and **Publisher** — and two more are in scope
as full workflows (WS-N, D11 approved), plus a per-publisher Owner/Maintainer split.

| Role                                       | Capability relevant to keys and modules                                                                                                                                                                                                                                            |
| ------------------------------------------ | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Administrator**                          | Everything: verify, review, publish, add or revoke any key, reserved ids and `official`, audit.                                                                                                                                                                                    |
| **Publisher**                              | Scoped by publisher membership: submit and manage that publisher's modules; manage that publisher's keys (add per D7, revoke own per D1a); view status. No action on another publisher's ids and no administration.                                                                |
| **Reviewer**                               | Works the review queue (claim, checklist, decide) and can trigger publication for an _approved_ submission. Cannot administer accounts, keys, verification, settings or the rule pack, cannot upload packages, and cannot review a publisher it belongs to (conflict of interest). |
| **Auditor**                                | Read-only across publishers, submissions, reviews, publications and audit events, plus export; no mutations; its own exports are audited.                                                                                                                                          |
| Per publisher: **Owner** vs **Maintainer** | Keep `PublisherMemberRole.Owner` (keys + members) and add a Maintainer level (uploads only). Being allowed to upload a module must not imply the right to add a signing key.                                                                                                       |

Notes:

- "Publisher" is a capability **plus a membership scope**, not a global membership: one account may
  belong to several publisher ids, and every key action is authorized against the publisher that owns
  the key — checked server-side, not in the Blazor page.
- Reserved ids (`store`, `dotnetcloud`, `dotnetcloud.*`) and the `official` flag stay Administrator-only.
- `verified` stays self-service (D3). The signed registry is no longer edited by hand: it is exported from
  the database and published by the automated signer (WS-M, D8). That makes the app's authorization layer
  a fleet-wide trust boundary — hence the server-side role checks here and the two-person rule for new
  keys (D7). The private signing key never enters the web app; it stays in the signing pipeline.

### 2.4 D1b — client implementation and operator procedure

**Rule.** An index signed by key `A` is refused when a _verified_ registry signed by a **different**
pinned key `B` lists `A` in `revokedKeys` (or lists one of `A`'s entries with `revokedAt`). A registry
signed by `A` that revokes `A` is ignored — a key cannot prove its own revocation.

**Where it runs** (`RemoteModuleIndexStoreService`):

1. `FetchAsync` — after the index verifies, call the registry path. If the rule fires, throw
   `ModulePackageException` naming `A`, `B`, the revocation timestamp and reason, plus the operator action
   ("pin the new store key"). The index is not cached.
2. **On registry refresh** — re-evaluate the in-memory index. If it is now revoked, drop `_index` and
   `_downloadBaseUri` and refuse until a valid index arrives, so a revocation published mid-run takes
   effect within one registry refresh.
3. **On cache read** — the cache state records the index signing key id; after verifying the cached
   index, apply the same rule whenever a verified registry is available.

**Ordering and failure semantics**

- The registry URL derives from configuration, not from the index content, so there is no circular
  dependency: fetch index → fetch/verify registry → decide.
- Registry unavailable or unverifiable ⇒ the rule does not fire; behaviour is exactly today's
  (pinned keys only). Log once at warning level.
- **One hop only.** If the revoking registry's own key is revoked by a third key, that is not resolved
  here; document the limit.
- Self-revocation (`B == A`) is ignored and logged once at information level.

**Why this does not deadlock**

A registry signed by `B` can only be verified by an instance that pins `B`. This is the documented
rotation overlap (pin current **and** previous). An instance that pins only the retired key never sees the
revocation and keeps trusting it: the mechanism accelerates retirement for instances that followed the
overlap procedure, it does not replace it.

**Operator procedure (store side — `KEY_MANAGEMENT.md` §5 and the revocation runbook)**

1. Register the new store key `B` and publish a registry signed by the current key.
2. Switch `STORE_SIGNING_KEY` to `B`; rebuild and sign the catalogue and the registry with `B`.
3. Ship `B` to instances as an additional pinned key; keep the overlap for at least one release cycle.
4. **Only then** publish the revocation of `A`, through the DB-driven publication (WS-M). A revocation
   published while the registry is still signed by `A` is ignored by design.
5. After the overlap, operators remove `A` from `TrustedKeys`.

**Docs to update when implemented (WS-E deliverable):** `docs/modules/MODULE_STORE.md` (revocation
section: the client rule, the overlap requirement, the "different key" constraint, and the one-hop limit),
the store's `docs/KEY_MANAGEMENT.md` §5 (the ordering above), `policy/REVOCATION_RUNBOOK.md` (store-key
compromise steps) and the `Modules:Store` configuration table.

**Tests**

- index by `A` + registry by `B` revoking `A` ⇒ index refused, cached index not written;
- registry by `A` revoking `A` ⇒ accepted, no rejection;
- registry unavailable ⇒ unchanged;
- revocation published on refresh ⇒ the in-memory index is dropped;
- cache read with a recorded index key id ⇒ the same rule applies.

### 2.5 D8 — per-client-fetch generation: feasibility, cost and the key-exposure limit

**Question:** can `publishers.json` be generated and signed on each client fetch, without code changes?

**Answer: not literally on each fetch, and not safely under the current trust model.**

1. **The protocol forces per-change generation.** A client fetches `publishers.json`, then
   `publishers.json.sig`, as **two separate requests**, and verifies the digest between them. If the server
   regenerates per request with `generatedAt = now`, the pair never matches and every refresh fails closed.
   The only correct form is: generate deterministically for a database version (`generatedAt` = last change),
   cache the immutable doc+sig pair, serve both from that snapshot, and keep the previous snapshot for a
   short grace window so an in-flight pair still matches.
2. **The crypto is free.** Ed25519 signs in ~46 µs (~21.5k signatures/s, measured with `openssl speed`);
   managed BouncyCastle is typically 0.2–1 ms. A 1 KB registry serialises in tens of µs; the DB read
   (~1–5 ms) dominates and is cacheable. A cached pair serves in well under a millisecond.
3. **Fleet load is trivial at normal TTLs.** Requests ≈ 2 × instances / TTL: 10k instances at 1 h ≈ 5.6 req/s,
   at 5 min ≈ 67 req/s, at 1 min ≈ 333 req/s. Only ~100k instances at 1 min (≈3.3k req/s) needs an edge cache.
   TTL expiry is bursty, so add `ETag`/`If-None-Match` and `stale-while-revalidate`.
4. **The real cost is trust, not CPU.** A signer on the request path holds a pinned store key, and the client
   accepts **any** pinned key for **both** documents (the index reader does not even check `Signature.File` —
   S-5). A web-tier compromise would then yield catalogue forgery for the whole fleet — exactly what keeping
   the key in CI prevents. Per-fetch signing buys only the CI publish latency (~1–2 min), while the client
   re-reads the registry once per `IndexCacheTtl` (1 h default): the TTL dominates either way.

**Zero-code way to get the intended outcome (fast revocation):** lower `Modules:Store:IndexCacheTtl` —
configuration only, e.g. 5–15 min. Fleet load stays trivial (point 3). This is the real lever; signing
speed is not the bottleneck.

**If the registry must be publishable without CI:** an online signer is possible, but only as:
(a) sign-on-change, never per request; (b) a separate process that owns the key and refuses anything that
is not a schema-valid registry document — its API must never accept arbitrary bytes (otherwise it is a
generic signing oracle); (c) an accepted risk that the store key is now online, with host compromise ⇒
index forgery until the client can enforce key purpose. The clean long-term version is a client rule that a
key may sign only one document type (config + code), which is a client change.

**Decision D9 — decided 2026-12-08:** **per change**, not per request. Generate the deterministic doc+`.sig`
pair when a registry-affecting database change is committed, and serve it from a versioned cache; clients
keep fetching the immutable pair at their own TTL. The mechanism is the **automated signing workflow**
(WS-M): the app dispatches the exported document, the workflow validates, signs and bot-commits it — no
human PR and no merge, but the key stays out of the web app. A **dedicated signer** (option b) remains a
deferred alternative if the ~1–3 min workflow latency ever matters, and **key-purpose separation**
(option c) is the prerequisite for ever putting signing on the request path.

---

## 3. Workstreams

### WS-A — Store: `verified` becomes mandatory (S-13, review §9)

**Merge this first; it is the only workstream with a data precondition.**

- `schemas/publishers.schema.json` — require `verified` for keyed publishers:
  `allOf: [{ if: { required: ["keys"], properties: { keys: { minItems: 1 } } }, then: { required: ["verified"], properties: { verified: { const: true } } } }]`.
- `StoreValidator.ValidateRegistry` — explicit rule with an actionable message (schema errors alone are
  opaque); keep the existing "verified but no keys" check.
- `PublisherRegistryService.AddKey` / `publishers add` — currently defaults a new publisher to
  `Verified = false`, which the new rule forbids, so the CLI path refuses a keyed add unless verified
  (explicit `--verified`, evidence never inferred). In the DB-driven flow (D8/WS-M) the dashboard is the
  normal path; the CLI stays a bootstrap/emergency tool that enforces the same rules. Authorization
  follows §2.3/WS-L: a Publisher may act only on its own publisher, and adding a _new_ key to an
  already-verified publisher needs an Administrator (D7).
- **Data:** `net.llabmik` is currently `verified: false` with key `net-llabmik-2026`. Complete its
  ownership proof and set `verified: true` in the same change (removal would de-trust every version it
  signed), and let CI re-sign the registry on `main`.
- Docs: `KEY_MANAGEMENT.md` §3, `admin/administration.md`, `SUBMISSION.md` §4,
  `user/publisher-onboarding.md` §4 — and delete the "CI updates `publishers.json` from verified keys"
  wording (no such sync exists; admission is the registry commit).
- **Acceptance:** `verify-publishers` fails on a keyed unverified publisher and passes on the current
  corpus; `publishers add` for an unverified publisher fails with the remediation text.
- **Risk:** low for clients (they ignore the new rule until WS-G), medium for publisher workflow.

### WS-B — Store: registry tombstone / monotonic revocation (S-7)

- Add a history check usable by `validate` and `verify-publishers`: compare the working
  `publishers.json` with the previously published one.
  - every key id present in the previous `publishers[].keys` and absent now must appear in
    `revokedKeys`;
  - every entry in `revokedKeys` must still be present (append-only).
- CI supplies the baseline with `git show HEAD~1:publishers.json` in `build-index.yml` and
  `publish-module.yml`; tolerate a missing file on the first run after adoption.
- **Acceptance:** removing a key without a revocation fails; removing `revokedKeys` entries fails;
  a normal publish passes.
- **Risk:** low; CI-only. Needs the same tolerance for shallow clones (document the `fetch-depth`).

### WS-C — Store: opsec and admission docs (S-16, S-13)

- Remove the host/path of the second signing-key copy from `KEY_MANAGEMENT.md` (§2 table and §8), and
  the internal host names/IPs from `admin/disaster-recovery.md`. Describe copies generically.
- State the admission rule in its D8 form: a key enters `publishers.json` only after an authorized
  database change (Publisher addition needs Administrator approval, D7) that the publication pipeline
  validated and signed; self-service verification alone is not admission.
- Owner decides on history rewriting (D5). If declined, note the residual disclosure in the review.
- **Acceptance:** `rg 'mint22|portal6|192\.168\.|hyperdrive'` returns nothing in the store repo docs.

### WS-D — Client: cache integrity (S-1)

- Cache the **signed byte pairs**, not re-serialised models: `index/index.json` + `.sig`,
  `index/publishers.json` + `.sig`, plus `state.json` (`sourceUrl`, `fetchedAtUtc`, `generatedAtUtc`).
- On every cache read, run the same `VerifySignature` + pin check as the network path; on failure,
  delete the cache and refetch. This also makes a `TrustedKeys` change take effect without a restart.
- Keep the existing source-binding check (`sourceUrl` must belong to a configured index URL) and the
  replay comparison against the cached `generatedAt`.
- **Acceptance tests:** tampered index / registry / signature / state on disk all result in a refetch
  or a refusal, never in a served document; a cache written by an older build is discarded cleanly.
- **Risk:** low; disk format only.

### WS-E — Client: store-key revocation through the registry (S-2)

- Record the verified index's signing key id. After a successful registry fetch/verify, apply D1b:
  if a **different** pinned key signed the registry and the registry revokes the index signer, reject
  the index (and stop serving the cached one) with a clear message. Ignore self-revocations.
- Re-check on registry refresh so a revocation published mid-run takes effect without a restart, and
  re-apply the rule when a cached index is read.
- **Full algorithm, ordering, failure semantics and the operator runbook: §2.4.**
- **Docs deliverable (when the code lands):** `docs/modules/MODULE_STORE.md` revocation section, the store's
  `KEY_MANAGEMENT.md` §5, `policy/REVOCATION_RUNBOOK.md` and the `Modules:Store` configuration table — as
  listed in §2.4.
- **Acceptance tests:** index by A + registry by B revoking A ⇒ refused; registry by A revoking A ⇒
  ignored; registry unavailable ⇒ pinned behaviour unchanged; revocation arriving on refresh stops an
  already-cached index; cache read applies the same rule.
- **Risk:** medium (new rejection path). No effect until the store publishes a revocation.

### WS-F — Client: freshness floor and bounded trust (S-4)

- Add `MinCatalogueGeneratedAt` and `MaxRegistryStaleAge` (D2).
- Stop renewing the cache timestamp on a failed refresh: keep the original `fetchedAtUtc` so staleness
  grows, and stop granting store-approved trust once the cached registry exceeds `MaxRegistryStaleAge`
  (local pins keep working). Log once, not per request.
- Reject an index or registry whose `generatedAt` is older than `max(cached, MinCatalogueGeneratedAt)`
  — including on a cold cache, closing the "validly signed old document" window.
- **Acceptance tests:** cold cache + old signed index ⇒ refused when the floor is set; failed refresh
  beyond `MaxRegistryStaleAge` ⇒ store approval stops, pins still verify; clock/TTL boundaries.
- **Risk:** low with defaults (floor null, 24 h staleness). Deployment must set the floor to benefit.

### WS-G — Client: bind publisher identity to the verifying key (S-3, S-13 client part)

- When trust came from the registry, compare the approved key's publisher id (and `verified`/`official`
  flags) with `manifest.publisher.id`; a mismatch is a **blocking** integrity issue (the store's own
  publisher pipeline cannot produce it, so the file did not come through that pipeline).
- Once WS-A is published, also reject a registry that lists keys for an unverified publisher (D3) —
  document rejection, fail closed, no config flag. This must ship **after** the cleaned registry is
  live (see §4).
- Surface `verified` separately from "store-approved" in the review DTO/CLI so approval is not read as
  identity verification.
- **Acceptance tests:** approved key of publisher B + manifest publisher A ⇒ refused; official
  catalogue entry present ⇒ still refused; keyed unverified publisher in the registry ⇒ document
  rejected; verified publisher ⇒ unchanged behaviour.
- **Risk:** medium for sideload workflows that put a "foreign" publisher id in the manifest; document
  the expected publisher id format in the packaging guide.

### WS-H — Client: parser and startup hardening (S-5, S-6, S-10)

- `ModuleStoreIndexReader.VerifySignature`: require `signature.File == "index.json"` (registry reader
  already does).
- `ModuleStorePublisherRegistryReader.Validate`: enforce `official ⇒ verified` (store validator already
  does).
- `ModuleStoreOptions.GetEffectiveTrustedKeys`: validate each pin at startup (base64, 32 bytes) and log
  a warning when a pin's key material differs from the registry entry for the same id.
- **Acceptance tests:** foreign `file` field refused; `official && !verified` refused; malformed pin
  produces one clear startup warning and still fails closed at verification.
- **Risk:** very low.

### WS-I — Client: rollback and restore verification (S-14, S-15)

- Keep the verified `.dncpkg` + `.sig` for every installed module (store cache already has them; copy
  on sideload) and record its sha256 in the install receipt (D6).
- `RollbackAsync` re-runs `InspectAsync` against that package before promoting; refuse if it is
  missing or no longer verifies (including a revoked/expired key).
- `BackupService.RestoreAsync` marks store-tier modules `Unverified`/`RestartPending`; a post-restore
  pass verifies them against receipts + registry before the supervisor starts them (D4).
- **Acceptance tests:** rollback with a revoked key ⇒ refused; tampered retained directory ⇒ refused
  or unused; restore of a backup containing a store module ⇒ module does not start until verified.
- **Risk:** medium (changes rollback/restore behaviour). Ship with an actionable error, not a silent
  refusal.

### WS-J — Cross-repo: compatibility job, docs, fleet guidance (S-8, S-9, S-12, F1, §8 item 6)

- Add a scheduled workflow that fetches the **published** `index/v1/index.json(.sig)`,
  `publishers.json(.sig)` and one package from `modules.dotnetcloud.net`, then runs the client
  verifiers (`ModuleStoreIndexReader`, `ModuleStorePublisherRegistryReader`, `ModulePackageVerifier`).
  A `LiveCatalogue` test category excluded from normal runs keeps the job small.
- Fix the doc statements that overstate enforcement (`KEY_MANAGEMENT.md` intro; `MODULE_STORE.md`
  revocation wording), align the clock-skew tolerance (client accepts bounded skew; store narrows its
  slack) and publish the fleet revocation SLA (TTL, failure behaviour, max staleness) next to the
  rotation runbook.
- **Acceptance:** the job is red when the published catalogue stops verifying with the pinned key; docs
  match the code paths named in the review.

### WS-K — Verification items from review §8

- Publish dispatch: confirm token scope/rotation, and make the publication workflows refuse a dispatch
  without an approved decision (payload carries the decision id, workflow verifies it). **Prerequisite for
  WS-M:** the dispatch token becomes a publication authority for the registry.
- Confirm the scanning gate is a hard block in `ReviewService`/`PublicationService`.
- Confirm branch protection / required reviewers for `publishers.json` and `index/`, and that no
  secret is reachable from PR-triggered workflows.
- Check the BouncyCastle pin against advisories in both repos.
- Confirm the `"ModuleStore"` HTTP handler has no custom certificate-validation callback.
- Separate review: the core self-update chain (`GitHubUpdateService` → updater client).

### WS-L — Store: roles, membership and key authority (D1a, D7, D8, §2.3)

Scope: role definitions, membership, and key/publication authority. The full reviewer and auditor
workflows are WS-N; both ship on the same role model.

- **Define and migrate the role set.** Global roles become `Administrator` and `Publisher` (today the app
  has `Member`, `Reviewer`, `Administrator`). Data migration: existing `Member` → `Publisher`,
  `Administrator` unchanged; no role gains a capability by accident, and 2FA enrolment state is preserved.
  This is the **store app's** role model — Gitea repository permissions are a separate layer.
- **Membership scoping, never client-supplied ids.** `Publisher` is a capability, not a scope: every action
  resolves the owning publisher from the entity (key → `PublisherSigningKey.PublisherId`, submission →
  `Submission.PublisherId`) and then checks membership plus `PublisherMemberRole` — `Owner` for keys and
  membership changes, `Maintainer` for uploads and submission edits. A request that carries a publisher id
  is ignored in favour of the resolved one.
- **Authorization policies on the server.** Named policies (`RequireAdministrator`,
  `RequirePublisherOwner`, `RequirePublisherMaintainer`) applied to every endpoint and page-group that
  touches publishers, keys, submissions, review decisions, publication state or audit. Reserved ids
  (`store`, `dotnetcloud*`) and `official` stay Administrator-only; mandatory TOTP is not bypassed by any
  role.
- **UI guards mirror the policies** (navigation, buttons, empty states), but the server check is the
  control — a Blazor page must never be the only barrier.
- **Key authority (D1a, D7, D8):** Administrator revokes any key; Publisher revokes only its own; new keys
  are staged and require Administrator approval; publication states (WS-O) are visible per change
  (`recorded → publishing → published | failed`) with an alert on a stuck revocation.
- **Migration and negative tests:** existing users keep access to their publishers; a downgrade takes
  effect mid-session; A cannot act on B by substituting key id, publisher id or submission id; a Maintainer
  cannot add or revoke keys; an Administrator can complete revocation end-to-end.
- **Docs:** role matrix in `admin/administration.md`, publishing/permissions split in
  `user/publisher-onboarding.md`.
- **D11 (approved):** adopt `Maintainer` now, and create `Reviewer` and `Auditor` as first-class roles here;
  their workflows are WS-N.
- **Dependency:** this work merges with WS-A and WS-M in step 1 — both need the policies to exist.
- **Risk:** low for the trust chain (server-side authorization), medium for existing accounts (role
  migration) — migrate with a reversible script and an audit entry per changed role.

### WS-M — Store: DB-driven registry publication (D8)

**Goal:** a registry-affecting change (publisher created/verified, key added and approved, key revoked)
becomes a signed `publishers.json` automatically, with no publisher-side git, CLI or PR.

- **Export:** build the registry document from the database (`Publishers`, `PublisherSigningKeys`,
  `PublisherVerifications`, revocation records) with the existing canonical serializer and a `generatedAt`
  that never moves backwards.
- **Validate before signing:** run the exported document through the same rules CI applies today
  (`StoreValidator.ValidateRegistry`, mandatory `verified`, tombstones against the previously published
  file per WS-B, duplicate/id/key checks). Invalid ⇒ refuse to publish and surface the reason; never sign.
- **Sign in the pipeline, not the app (D9):** on a committed DB change, dispatch the exported document to
  a signing workflow holding `STORE_SIGNING_KEY`; the workflow re-validates the received bytes, signs
  (`sign-publishers`), commits as the bot and calls back. Reuse the `publish-module.yml` pattern; the web
  app never holds the key. Concurrency-group the workflow so two publications cannot race on git, and let
  `CatalogueOverlay` refresh/callback publish the new pair within seconds of the commit.
- **Trigger and coalesce:** enqueue on every committed DB change, debounce bursts into one publication,
  idempotent retry with backoff, per-change state `recorded → publishing → published | failed`.
- **Visibility:** admin UI (WS-O) lists pending/failed publications; a failed publication of a **revocation** is
  an alert, because it is not fleet-effective until published.
- **Bootstrap and drift:** `StoreHistoryImporter` keeps seeding the DB from the last signed file; a startup
  check warns when the DB and the published registry differ.
- **Bot identity must not depend on a mailbox (D10, approved).** A git committer email is commit metadata
  only — nothing is delivered to it and no account needs to exist. Keep `user.name "dotnetcloud-store-bot"`
  and switch `user.email` in `build-index.yml` (`:44`, `:132`) and `publish-module.yml` (`:51`, `:212`) to
  `store-bot@noreply.dotnetcloud.net` (no catch-all on that subdomain). Do not create a mailbox for it.
- **The bot commit is the existing pattern, not a new mechanism:** `build-index.yml` already pushes
  `chore(index): rebuild signed catalogue [skip ci]` and `publish-module.yml` pushes
  `chore(store): publish approved package [skip ci]`, both as `dotnetcloud-store-bot` via `GITEA_TOKEN`,
  then callback so the app's `CatalogueOverlay` refetches the signed files at that commit. WS-M reuses that
  identity and deployment path instead of inventing a second one.
- **Acceptance:** (a) an Administrator revoking a key in the UI yields a new signed registry containing
  it in `revokedKeys`, with no manual step; (b) an export that violates the verified rule is refused
  before signing; (c) a failed dispatch is visible and retriable; (d) one bot commit per publication;
  (e) change→served latency is measured and logged, with an alert when it exceeds the SLA (the client TTL
  remains the dominant revocation delay).
- **Docs:** rewrite `SUBMISSION.md` §4 and `user/publisher-onboarding.md` §4 (register via the dashboard,
  not `publishers add`), and `admin/administration.md` ("the app never writes `publishers.json`" becomes
  "the app records changes; the publication pipeline writes and signs the registry"). Record the
  compromise/revocation procedure next to the publication states.
- **Risk:** the app authorization layer becomes a fleet-wide trust boundary (§2.2). Mitigations: WS-L
  role checks, D7 approval, audit, and signer-side re-validation. The dispatch token is now a publication
  authority, so WS-K item 1 is a prerequisite for this workstream, not a follow-up.

### WS-N — Store: reviewer and auditor workflows (D11)

**Roles** (created in WS-L): `Reviewer` and `Auditor`, alongside `Administrator` and `Publisher`.

**Review workflow**

- **Queue:** submissions enter a review queue; a Reviewer claims one server-side (visible to the owner and
  in the state machine) and sees the checklist (`ReviewChecklistEvaluator`), scan results, the
  manifest/capability diff against the currently published version, and the source tag.
- **Decision:** approve / reject / request changes, with a comment. Transitions go through
  `SubmissionStateMachine` + `ReviewService` only — pages never write state directly.
- **Approval triggers publication** through the existing `PublicationService` dispatch; the publication
  state (`recorded → publishing → published | failed`) is shown on the submission.
- **Separation of duties:** a Reviewer cannot be a member of the submitting publisher (checked against
  membership), cannot upload packages, and cannot administer accounts, keys, verification, settings or the
  rule pack. Administrator retains all rights, audited.
- **Two-person review (configurable, default on):** required for a new publisher's first publication and
  for any capability or user-consent-scope _increase_; single review otherwise.
- **Revisions and notifications:** a requested-changes revision returns to the same reviewer with a diff;
  decisions notify the owner through the existing `NotifyOwnerAsync` path.

**Audit workflow**

- Immutable, append-only audit (already the model). Auditor reads across publishers, submissions, reviews,
  publications and audit events, and exports CSV/JSON with filters (date, actor, entity, action).
- Exports are themselves audited, contain no credentials or private package material, and every mutating
  endpoint returns 403 for the role.
- Retention and export format documented; incident-response use case in `docs/admin/audit-and-incident-response.md`.

**Negative tests (role × action matrix)**

- Reviewer/Auditor get 403 on every administrative, key, verification, settings and rule-pack endpoint;
  Auditor gets 403 on every mutating endpoint, including review decisions.
- A Reviewer who belongs to the publisher cannot claim or approve its submission.
- Reviewer cannot approve twice, cannot skip the state machine, cannot publish an unapproved submission.
- Two-person rule: the second approval is enforced where configured; a single reviewer is blocked.
- A mid-session role change takes effect without re-login; audit records the actor **and role** at decision
  time.
- Auditor export is audited; the export excludes secrets.

**Acceptance:** no review decision can be produced by direct DB writes or a UI shortcut; every decision,
role change and export produces an audit event; the queue is driven only by the state machine.

**Risk:** medium — it touches the publication trigger. Mitigated by keeping all transitions in
`ReviewService`/`SubmissionStateMachine`, the negative matrix, and audit on every path.

### WS-O — Store: administration console (roles, keys, publication, revocation)

One operator surface for everything this plan adds. Server-authorized on every page and POST; every
state-changing action writes an audit event with actor **and** role.

- **Users & roles** (`/admin/users`): list/search accounts with global role, 2FA state and publisher
  memberships; assign or remove `Administrator`, `Publisher`, `Reviewer`, `Auditor`; add/remove publisher
  membership and set `Owner`/`Maintainer`; show the effective permissions before saving. Guards: cannot
  remove the last Administrator, cannot self-demote, a role change requires a fresh TOTP check.
- **Publishers & keys** (`/admin/publishers` + detail): publisher status (`verified`, evidence method and
  timestamp), keys with validity window and revocation state, **pending key additions awaiting
  Administrator approval** (D7), a revoke action (D1a) that records the change and triggers WS-M, and the
  registry-change history with `recorded → publishing → published | failed` plus retry.
- **Verification queue:** ownership proofs (DNS TXT / GitHub), evidence and timestamps. Verification stays
  self-service (D3); the page shows state and the decision record, it does not gate it.
- **Publication:** last signed index/registry (`generatedAt`, signing key id, change→served latency),
  pending/failed publications with retry, and a "republish registry" action for drift recovery between the
  DB and the published file.
- **Revocation/takedown:** entry point to the existing yank flow plus store-key revocation status;
  destructive actions require typed confirmation and are audited.
- **Audit:** extend the existing `Pages/Admin/Audit` with the filters and export the `Auditor` role uses
  (WS-N).
- **Safety rules:** no direct editing of `publishers.json`; only public keys and fingerprints are shown;
  anti-forgery tokens on every form; a disabled button is never the control — the POST is re-authorized
  server-side.
- **Acceptance:** role × page matrix (403 on unauthorized GET and POST); last-admin protection;
  self-demotion blocked; key-add approval completes end-to-end; revoke→publication states are visible and
  retriable; every action appears in the audit log with the actor's role.

**Risk:** medium — this is the primary operator surface for the D8 flow, so a bug here can publish or
block a revocation. Test with the same negative matrix as WS-N.

---

## 4. Release sequence (the ordering is the control)

| Step | Repo   | Action                                                                                         | Why                                                                                                           |
| ---- | ------ | ---------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------- |
| 0    | Store  | Verify `net.llabmik`, publish and sign a compliant registry                                    | The rule cannot ship against a corpus that violates it                                                        |
| 1    | Store  | WS-A + WS-B + WS-C + WS-L + WS-M (one PR series, CI green on merge)                            | Enforces admission, append-only keys, role-scoped authority and automated publication; old clients unaffected |
| 2    | Store  | Publish the (unchanged) catalogue; confirm with `verify-index` + `verify-publishers`           | Baseline for the client release                                                                               |
| 3    | Client | WS-D, WS-E, WS-F, WS-H, WS-I release                                                           | All are backwards compatible; S-2 has no effect until a revocation is published                               |
| 4    | Client | WS-G release (publisher binding + mandatory-`verified` registry check)                         | Safe only because step 0/1 made the published registry compliant                                              |
| 5    | Store  | On the next key rotation, revoke the retired store key (DB action → WS-M publication)          | Becomes fleet-effective once step 3 is deployed                                                               |
| 6    | Both   | WS-J docs, SLA, compatibility job; WS-K follow-ups                                             | Closes the loop and prevents regression                                                                       |
| 7    | Store  | WS-N reviewer/auditor workflows + WS-O administration console (after step 1 creates the roles) | Independent of the trust chain; needed before the store has staff                                             |

Do not invert steps 3 and 4: a client that rejects keyed unverified publishers, shipped before the
registry is clean, disables store approval across the fleet on the next refresh.

### 4.1 Branches, pull requests and merge order

Every change lands through a **fix branch + PR in the repository that owns it**; `main` receives only
merged PRs. Branch names carry no host names, IPs or key material.

| Step | Repo        | Branch (cut from `main`)                                                                                                                                                                             | Workstreams                  |
| ---- | ----------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------- |
| 0–1  | ModuleStore | `fix/registry-verified-mandatory`, `fix/registry-key-tombstones`, `fix/roles-publisher-key-authority`, `fix/registry-db-publication`, `fix/registry-docs-opsec` (separate PRs, merged in this order) | WS-A, WS-B, WS-L, WS-M, WS-C |
| 3    | DotNetCloud | `fix/store-cache-integrity`                                                                                                                                                                          | WS-D                         |
| 3    | DotNetCloud | `fix/store-key-revocation`                                                                                                                                                                           | WS-E                         |
| 3    | DotNetCloud | `fix/store-freshness-floor`                                                                                                                                                                          | WS-F                         |
| 3    | DotNetCloud | `fix/store-verifier-hardening`                                                                                                                                                                       | WS-H                         |
| 3    | DotNetCloud | `fix/module-rollback-restore-verify`                                                                                                                                                                 | WS-I                         |
| 4    | DotNetCloud | `fix/store-publisher-binding`                                                                                                                                                                        | WS-G                         |
| 6    | Either      | `fix/store-compat-job`, doc branches (`fix/store-docs-revocation-wording`, `fix/registry-docs-opsec`)                                                                                                | WS-J, WS-K                   |
| 7    | ModuleStore | `fix/review-audit-workflows`                                                                                                                                                                         | WS-N                         |
| 7    | ModuleStore | `fix/admin-console`                                                                                                                                                                                  | WS-O                         |

Rules:

- **Store branches merge first, in the §4 order.** `build-index.yml` only signs on `main`, so a branch
  proves the new rule with local/dry-run validation and the signed registry is produced on merge. The
  branch that adds the mandatory `verified` rule must include the compliant `net.llabmik` entry, so
  `validate.yml` (which runs on `pull_request`) is green on the PR rather than red at adoption.
- **Client `fix/store-publisher-binding` merges last** — it carries the mandatory-`verified` registry
  check and is only safe once the cleaned registry is published. Mark that PR "merge after store
  release" and do not stack later client work on top of it until it lands.
- **Serialize or share branches on `ModulePackageInstaller.cs`** (WS-G and WS-I): one PR the reviewer
  can read as a single change to the install path, or strict ordering — not two parallel edits.
- **Each PR names the finding ids it closes** (S-1…S-16) and the hostile-input test that proves it;
  PR titles/descriptions follow the repository's no-topology rule.
- **The owner opens and merges PRs; automation prepares branches.** The agent cuts the fix branch,
  runs build/tests, reports the diff and the evidence, and never commits to `main` or pushes one.
- **Branch hygiene:** rebase on `main` before merge, no force-push on a branch under review, delete
  after merge, no secrets or `*.key.json` in any branch (the store's secret scan enforces this).

---

## 5. Test strategy

- **Unit (both repos):** every acceptance bullet above; hostile-input cases are regression tests, not
  niceties (repo rule: add a hostile-input test with each security fix).
- **Integration (client):** tampered disk cache, revoked key paths, rollback/restore, cold-start replay.
- **Cross-repo (scheduled):** WS-J's live catalogue job — the only test that exercises the real signed
  artefacts end to end.
- **Manual before release:** an admin install of a store package with the store unreachable (pins only);
  a rotation rehearsal with both keys pinned and the old one revoked.

## 6. Risks

| Risk                                                              | Mitigation                                                                                                             |
| ----------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------- |
| Client enforcement lands before the registry is clean             | Step order in §4; the compatibility job fails loudly                                                                   |
| `MinCatalogueGeneratedAt` set wrongly blocks a legitimate publish | Nullable default; the error names both timestamps; store publishes are monotonic (`generatedAt` never moves backwards) |
| Pinned-only operators see trust loss after WS-A                   | Unverified keys remain usable via `Modules:Store:TrustedKeys`; document it in the release notes                        |
| Sideload workflows break on the publisher-binding check           | Expected publisher id documented in the packaging guide; the error names both ids                                      |
| Rollback/restore become harder in an incident                     | Refusals are actionable and audited; the cached package is what the installer already downloaded                       |

## 7. Effort

| Workstream                          | Repo   | Size                                         |
| ----------------------------------- | ------ | -------------------------------------------- |
| WS-A mandatory verified             | Store  | S–M (plus publisher proof for `net.llabmik`) |
| WS-B tombstones                     | Store  | S                                            |
| WS-C docs/opsec                     | Store  | S                                            |
| WS-D cache integrity                | Client | M                                            |
| WS-E store-key revocation           | Client | M                                            |
| WS-F freshness floor                | Client | M                                            |
| WS-G publisher binding              | Client | S                                            |
| WS-H parser/startup                 | Client | S                                            |
| WS-I rollback/restore               | Client | M                                            |
| WS-J compatibility job + docs       | Both   | S–M                                          |
| WS-K verification items             | Both   | S each; core updater separate                |
| WS-L role model + key authority     | Store  | S–M                                          |
| WS-M DB-driven registry publication | Store  | M–L                                          |
| WS-N reviewer/auditor workflows     | Store  | M–L                                          |
| WS-O administration console         | Store  | M                                            |
### 7a. Implementation status (2026-12-08)

| Workstream                          | Status               | Evidence                                                                                                                  |
| ----------------------------------- | -------------------- | ------------------------------------------------------------------------------------------------------------------------- |
| WS-A mandatory `verified`           | ✓                    | store #10 — schema `allOf`, validator rule, `publishers add --verified`, `net.llabmik` `verified: true`                    |
| WS-B tombstones                     | ✓                    | store #10 — `ValidateRegistryHistory` + `--baseline-registry` in `validate`, `verify-publishers` and CI                    |
| WS-C opsec + admission docs         | ✓                    | store #10 — `KEY_MANAGEMENT.md`, `REVOCATION_RUNBOOK.md` §4a, `admin/administration.md`                                     |
| WS-D cache integrity                | ✓                    | client #234 — signed byte pairs + `state.json`, re-verified on every read                                                  |
| WS-E store-key revocation           | ✓                    | client #234 — registry re-checked on refresh and on cache read                                                             |
| WS-F freshness floor                | ✓                    | client #234 — `MinCatalogueGeneratedAt`, `MaxRegistryStaleAge`, a failed refresh no longer renews the clock                 |
| WS-G publisher binding              | ✓                    | client #234 — `SIGNATURE_PUBLISHER_MISMATCH`, trust tier from the verifying key                                            |
| WS-H parser/startup                 | ✓                    | client #234 — `signature.File` symmetry, keyed-unverified refusal, `IValidateOptions` warnings                             |
| WS-I rollback/restore               | ✓                    | client #234 — retained packages, `VerifyRetainedVersionAsync`, restore holds modules until re-verified                      |
| WS-J compatibility job + docs       | ✓                    | client #234/#235 — `store-catalogue-compat.yml` (fails when the pin is unset), `MODULE_STORE.md`, fleet guidance            |
| WS-K verification items             | ✓ except core updater | store #10 item 1 (constant-time callback token); **the core `GitHubUpdateService`/updater still needs its own review**     |
| WS-L roles + key authority          | ✓                    | store #10 — Administrator/Publisher/Reviewer/Auditor, `PublisherMembershipHandler`, two-person key approval                 |
| WS-M DB-driven publication          | ✓                    | store #10 — `RegistryPublicationService`, `sign-registry.yml`, `Recorded → Publishing → Published \| Failed`               |
| WS-N reviewer/auditor workflows     | ✓                    | store #10 — claim/decide through `ReviewService`/`SubmissionStateMachine`, conflict-of-interest, audited export             |
| WS-O administration console         | ✓                    | store #10 — `/admin/users`, `/admin/registry`, stalled-publication banner and retry (store #13)                             |
| Follow-ups found by live testing    | ✓                    | store #11 `.gitattributes` byte-exactness, #12 republish `NullReferenceException`, #13 stalled publications, #14 retry-replay + `generatedAt` monotonicity, #15 deploy registry/signature guard |

**Live evidence.** The store published its registry through the whole chain three times on 2026-12-08 (bot
commits `3a2b640`, `d15b2b6`, `23625bb`). The served `publishers.json` verifies with `store-2027`
(`3f3135a5…`, `generatedAt 15:51:32Z`), the client's `LiveCatalogueCompatibilityTests` passes against it,
and the production client (v0.7.6, commit `8209ce95`) verified the live catalogue for all five installed
store modules during its deploy.

## 8. Out of scope

- Per-module OS isolation (the trust-boundary statement in
  `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md` §4.1); it would change S-1's severity, not its fix.
- Administrator sign-off for `verified` (D3 keeps it self-service).
- Threshold signing / multiple store keys, and a TUF-style timestamp/snapshot role split — worth
  revisiting if the store becomes a higher-value target, but not required to close these findings.
