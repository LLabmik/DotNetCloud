# Security review — signing-key trust chain between DotNetCloud and the module store

**Date:** 2026-12-08
**Scope:** how a DotNetCloud instance decides whether a module store signing key is trusted, end to end —
reviewed against the intended deployment of one module store serving many independent instances (§2.1)
**Revisions reviewed:** `DotNetCloud` `961a35d7` (main) · `DotNetCloud.ModuleStore` `6da68c1` (main)
**Status:** read-only review. **No code or configuration was changed.**

---

## 1. Scope and method

Reviewed the client-side trust path (fetch → verify → cache → install) and the store-side counterpart
(registry authoring → package validation → catalogue signing → CI gates):

| Area                                      | Files                                                                                                                                                         |
| ----------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Ed25519 primitives, detached signatures   | `src/Core/DotNetCloud.Core.Packaging/Ed25519Signature.cs`                                                                                                     |
| Package verification                      | `src/Core/DotNetCloud.Core.Packaging/ModulePackageVerifier.cs`                                                                                                |
| Store client, index/registry fetch, cache | `src/Core/DotNetCloud.Core.Server/Packaging/RemoteModuleIndexStoreService.cs`                                                                                 |
| Index parsing/verification                | `src/Core/DotNetCloud.Core.Server/Packaging/ModuleStoreIndex.cs`                                                                                              |
| Registry parsing/verification             | `src/Core/DotNetCloud.Core.Server/Packaging/ModuleStorePublisherRegistryReader.cs`, `src/Core/DotNetCloud.Core/Modules/Store/ModuleStorePublisherRegistry.cs` |
| Trust configuration                       | `src/Core/DotNetCloud.Core.Server/Packaging/ModuleStoreOptions.cs`, `ModuleStoreSettingsProvider.cs`, `ConfiguredModuleStoreService.cs`                       |
| Install decision                          | `src/Core/DotNetCloud.Core.Server/Packaging/ModulePackageInstaller.cs`                                                                                        |
| Local feed                                | `src/Core/DotNetCloud.Core.Server/Packaging/LocalModuleFeedStoreService.cs`                                                                                   |
| Store tooling                             | `tools/DotNetCloud.ModuleStore.Tools/{StoreSigning,StorePackageReader,StorePolicy,StoreIndexBuilder,PublisherRegistryService,StoreValidator}.cs`              |
| Store serving/CI                          | `src/DotNetCloud.ModuleStore.Web/Infrastructure/CatalogueOverlay.cs`, `.github/workflows/{build-index,publish-module,validate}.yml`                           |
| Tests                                     | `tests/DotNetCloud.Core.Server.Tests/Packaging/*`, `tests/DotNetCloud.Core.Packaging.Tests/*`, store `tests/*`                                                |

---

## 2. Trust chain as implemented

```mermaid
flowchart TD
    A["Operator config<br/>Modules:Store:TrustedKeys<br/>(keyId → base64 public key)"] -->|pinned keys| B
    B["index.json + index.json.sig<br/>(SHA-256 bound, Ed25519)"] -->|signed index| C[Downloaded .dncpkg]
    B --> D["publishers.json + publishers.json.sig<br/>(same pinned key)"]
    D -->|approved key ids,<br/>minus revokedKeys / revokedAt| E["Package .sig verification<br/>(pinned ∪ store-approved − revoked)"]
    C --> E
    E -->|pass| F["Install + bind byte SHA-256<br/>(ExpectedSha256)"]
    E -->|trust-only failure| G["Untrusted ⇒ requires<br/>--allow-unverified + Modules:Store:AllowUnverified"]
    E -->|revoked| H["Blocking — no override"]
```

Key properties:

- **Two anchors only.** Pinned store keys sign the catalogue _and_ the publisher registry; publisher
  keys sign packages. A publisher key is trusted either because it is pinned locally or because the
  signed registry approves it (`Modules:Store:TrustStoreApprovedKeys`, default **true**).
- **The store can never inject a trusted key.** `TrustedKeys` is configuration-only; the admin
  "store URL" override (`SystemSettings.ModuleStoreIndexUrl`) cannot change pins.
- **Revocation beats pinning** for publisher keys, and `SignatureKeyRevoked` is never overridable
  (`TrustIssueCodes` in `ModulePackageInstaller.cs` deliberately excludes it).
- **Store side binds key → publisher**: `StorePolicy.Validate` refuses a package whose manifest
  `publisher.id` is unregistered, and refuses a signature whose key belongs to a _different_
  publisher (`StorePolicy.cs:384–408`).
- **Two key sets, one gate.** Store onboarding is self-service: a member creates a publisher id and
  pastes an Ed25519 **public** key (`PublisherService.CreateAsync`), then proves ownership itself
  with a DNS TXT record or a GitHub file (`PublisherService.VerifyAsync`), which sets
  `verified = true` with no administrator approval. That key is trusted only **inside the app**, for
  upload/review checks (`PublisherRegistryProvider` merges `Verified` rows); the app never writes
  `publishers.json`. Client trust begins only when the key is committed to `publishers.json`
  (`publishers add` + PR) and signed by CI on `main`. "Verified by the store app" and "approved by
  instances" are therefore different sets today (S-13), and `verified` is a domain-control claim, not
  a DotNetCloud identity vetting.
- **CI signs only what is on `main`**: `build-index.yml` triggers on `push` to `main` (and manual
  dispatch); `publish-module.yml` is `workflow_dispatch`-only and clones `main`. No workflow signs a
  PR head. Private key comes from `STORE_SIGNING_KEY`, is written `umask 077` to the runner temp and
  deleted with `if: always()`.

**Assessment:** the cryptographic core of this chain is well built. Every signature is Ed25519 over a
32-byte SHA-256 digest of the exact served bytes, with strict length checks and the algorithm fixed by
key id rather than read from the document. The weaknesses below are all at the _edges_ — where
documents are cached, where publisher identity is taken on trust, and where the store's revocation
list is (or is not) applied.

### 2.1 Deployment model this review assumes: one store, many independent instances

The intended deployment is a **single public module store (plus mirrors/CDN) serving a large, growing
population of independent DotNetCloud instances that do not coordinate with each other**. Every
instance verifies independently; the store has no push channel, no fleet telemetry and no ability to
force a re-check. That changes the review in four ways, and the ratings below assume it:

1. **Enforcement is only as fast as the slowest instance.** A yank or a key revocation takes effect
   when an instance next refreshes `IndexCacheTtl` (default 1 h) — and `GetPublisherRegistryAsync`
   renews the TTL on a failed refresh (`:209–268`), so an instance that cannot reach the store keeps a
   stale trust decision indefinitely. The worst case, not the median, is the fleet's revocation SLA
   (S-4).
2. **Pinned key sets are _supposed_ to differ across the fleet.** The documented rotation procedure
   tells operators to pin current **and** previous keys, so "some instances still pin `store-2026`" is
   the designed steady state, not an anomaly. A store-side revocation is therefore the only mechanism
   that can retire an old store key without editing every instance's configuration — which is why the
   missing registry-to-store-key revocation path (S-2) is rated **HIGH** in this deployment model.
3. **Cold cache is a recurring production state, not an edge case.** Every new instance, restored
   backup, fresh container or re-imaged host starts with no cache and will accept any signature-valid
   historical index/registry (S-4.2). Provisioning automation multiplies the exposure.
4. **Blast radius is asymmetric.** A store-side mistake or compromise (a key registered to the wrong
   publisher, a compromised publisher account, a bad signed commit) reaches **every** instance at
   once; a per-instance problem (S-1) stays local — unless the fleet is provisioned from a shared
   image or backup, in which case a poisoned cache can be cloned. The registry-commit (PR/CI) gate
   for `publishers.json` and the CI signing boundary are therefore the fleet-wide security controls;
   the client-side cache shortcuts are a lateral-movement concern inside one instance.

Everything below is a per-instance code path, so findings are written per instance; each entry states
whether the impact stays local or propagates fleet-wide.

---

## 3. Findings

Severity reflects impact × realistic preconditions **for the deployment model in §2.1** (one store,
many independent instances); where a finding propagates across the fleet it says so. Nothing here is a
"remote unauthenticated compromise of the store trust anchor" — the pinned-key chain holds.

### S-1 — HIGH (conditional): the on-disk publisher-registry cache is trusted without re-verifying its signature

**Where:** `RemoteModuleIndexStoreService.TryReadPublisherRegistryCacheAsync` (`:868–915`) parses
`<CachePath>/index/publishers.json` with `ModuleStorePublisherRegistryReader.Parse` and **never** calls
`VerifySignature`. `WritePublisherRegistryCacheAsync` (`:918+`) stores a _re-serialised_ copy, so the
cached bytes are not even the signed bytes and can never be re-verified afterwards.

**Why it matters:** the cached registry is the input that decides which `keyId → publicKey` pairs are
"store-approved". With the default `TrustStoreApprovedKeys = true`, an attacker-chosen key in that
cache verifies their own packages with `TrustSource = store-approved`, **no** `--allow-unverified`,
and no admin warning — the review screen shows a normal community-tier, signed install.

**Precondition:** write access to `DOTNETCLOUD_DATA_DIR/store-cache/`. This repository documents that
module hosts run as the same OS account as the core process (§4.1 "Trust-boundary statement",
`docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md:211: the sandbox is an API, configuration and
data-layer boundary — not an OS boundary`). A malicious or compromised store-tier module can
therefore reach the cache directory.

**Chain:** malicious module writes `publishers.json` + `publishers-state.json` with its own key →
core restarts (or TTL expires) → admin installs a package signed with that key → installer reports it
as trusted/store-approved → module runs with its granted capabilities.

**Fleet impact:** local to one instance — it needs write access to that instance's data directory.
It becomes fleet-wide only where instances are cloned from a shared image, snapshot or backup that
carries `store-cache/`.

**Note on the existing rationale.** `WriteCacheAsync` justifies the same shortcut for the _index_
("a writer able to reach this directory can already replace the installed modules"). That reasoning
is weaker for the **registry**, because the registry cache grants _key trust_ and converts later
installs from "unverified" to "trusted"; the index cache alone cannot approve a key.

**Suggested fix:** cache the signed byte pairs (`index.json` + `.sig`, `publishers.json` + `.sig`) and
re-run `VerifySignature` + pin check on every cache read, exactly as the network path does. If
verification fails, discard the cache and refetch (fail closed). The index cache should get the same
treatment even though its blast radius is smaller (catalogue manipulation: fake yanks, downgrades,
entry removal — package signatures still cannot be forged).

---

### S-2 — HIGH: a revoked **store** key cannot be disabled through the signed registry

**Where:** `FetchAsync` (`:360–410`) and `FetchPublisherRegistryAsync` (`:442–485`) verify only
against `ModuleStoreOptions.GetEffectiveTrustedKeys()` (`ModuleStoreOptions.cs:172`). The verified
registry's `revokedKeys` is applied to _package_ keys (`ModulePackageInstaller.cs:134–160`) but never
to the key id that signed the index or the registry itself.

**Why it matters:** the documented compromise response for the store key is "rotate, re-sign, have
operators pin the new key" — but there is no mechanism for the store to say _"stop trusting
`store-2026`"_ that instances act on. After a compromise, any instance still pinning the old key keeps
accepting an index signed with the stolen key, and the attacker can publish a registry that deletes
their own revocation entry. Fleet-wide disablement requires a configuration change on every instance.

**Fleet impact:** fleet-wide, and directly caused by the deployment model. Because instances are
_expected_ to pin the previous key during a rotation window (§2.1 point 2), the population that still
trusts a compromised key is large by design and only shrinks as each operator updates configuration —
the store's signed registry currently cannot shrink it at all.

**Suggested fix (design-level):** fetch and verify the registry before accepting a catalogue, and
reject an index whose `keyId` appears in the _verified_ registry's `revokedKeys` — with the caveat
that a registry signed by the key being revoked cannot revoke itself (only accept a revocation
published by a different pinned key). Keep `RevokedKeyIds` as the offline kill switch.

---

### S-3 — MEDIUM: publisher identity is not re-bound to the signing key on the client

**Where:** `ModulePackageInstaller.InspectAsync` takes `PublisherId`/`PublisherName` from the
package's own `manifest.json` (`:305–306`), and derives the displayed tier from the catalogue entry
for `id@version` (`ResolveStoreListingAsync`, `:1150–1176`) regardless of which publisher owns the key
that actually verified the signature.

**Store-side comparison:** the store _does_ enforce this binding (`StorePolicy.cs:384–408`) — manifest
publisher must be registered, and the signing key must belong to that publisher. The client does not
repeat the check on the sideload path, even though the registry it just fetched records the key's
owner (`ModuleStoreApprovedKey.PublisherId`).

**Why it matters:** a package named `dotnetcloud.<module>-<version>.dncpkg`, signed with a
non-official registry-approved key, is displayed with `publisher = dotnetcloud` and — when the
catalogue happens to list the same `id@version` — that entry's `official`/`verified-publisher` tier.
`InstalledModules.PublisherId` then records the spoofed value. Nothing here grants extra capabilities
(`ModuleStoreTrustTier` is display/CLI-warning only today), but it defeats the "who built this"
signal an administrator is being asked to rely on.

**Precondition:** the administrator installs the file (admin UI upload, CLI `--from-file`, local
feed). Packages downloaded through the signed index are not affected, because the index pairs each
version with its own signature key.

**Fleet impact:** local to the instance where the file is installed, but the decision is repeated
independently on every instance, so there is no central place that could notice the mismatch either.

**Suggested fix:** when trust came from the registry, compare the approved key's owner publisher id
(and its `official`/`verified` flags) with `manifest.publisher.id`; refuse, or degrade to
`community`/`unverified` and say why. Prefer deriving the tier from the _verifying key's_ publisher
over the catalogue entry's `id@version`.

---

### S-4 — MEDIUM (HIGH across a fleet): revocation and freshness depend on reaching the store, with no absolute floor

**Where:** `GetPublisherRegistryAsync` (`:209–268`) serves the cached registry on transport failure
and pushes `_publisherRegistryCachedAtUtc = now`, so the copy is never considered stale again while
the store is unreachable. Replay protection is relative to the cached document only
(`EnsureNoReplay :470–485`, `EnsureNoPublisherRegistryReplay :509–525`).

**Consequences:**

1. **Revocation deferral.** An attacker who can block the store host (firewall, DNS) keeps a
   compromised publisher key productive indefinitely — including a key the operator also pinned, since
   revocation only arrives with a fresh registry.
2. **Rollback on a cold cache.** On a fresh install, a cleared `store-cache`, or any second instance,
   a _validly signed but old_ index/registry (pre-yank, pre-revocation) is accepted. Both are
   signature-valid; only `generatedAt` vs cache protects against replay, and there is no cache yet.
3. **Repeated cold starts.** With one store and a continuously growing instance population, "no cache
   yet" is a permanent production condition (new installs, restores, re-imaged hosts), so the window
   in (2) is always open somewhere in the fleet.

**Fleet impact:** fleet-wide and recurring. Revocation latency is bounded by the slowest instance's
TTL _and_ extended indefinitely by any instance that cannot reach the store, while cold starts keep
re-opening catalogue rollback across the population.

**Suggested fix:** pin a `Modules:Store:MinCatalogueGeneratedAt` (or persist the high-water mark
outside the cache directory) and reject older documents; optionally drop store-approved trust after a
bounded number of failed refreshes instead of renewing the TTL forever.

---

### S-5 — LOW: `index.json.sig` does not validate its `file` field

`ModuleStorePublisherRegistryReader.VerifySignature` enforces `signature.File == "publishers.json"`
(`:78–82`); `ModuleStoreIndexReader.VerifySignature` (`ModuleStoreIndex.cs:187`) has no equivalent
check. The SHA-256 binding prevents exploitation (the digest must match the served bytes), but the
asymmetry means the client would accept a `.sig` that names a different document if the hash ever
collided or the digest check were reordered. Add the same `file == "index.json"` assertion.

---

### S-6 — LOW: the client accepts registry documents the store's own validator rejects

`ModuleStorePublisherRegistryReader.Validate` checks ids, duplicates and key length, but not
`official ⇒ verified` (the store refuses that combination: `StoreValidator.cs:163`). The client then
maps `publisher.official` straight to `ModuleStoreTrustTier.Official` for keys it approves
(`ModulePackageInstaller.cs:284–291`). Only a store-key compromise could produce such a document, but
the verifier should not accept a document its own trust model calls impossible.

---

### S-7 — LOW: `publishers.json` has no tombstone rule for removed keys

The index builder refuses to drop a published version without a `yanked.json` record
(`StoreIndexBuilder.cs`, append-only guard). There is no equivalent for the registry: deleting a key
from a publisher entry stops approval for unpinned clients, but every instance that pinned the key
keeps trusting it, and `validate` / `verify-publishers` do not flag the disappearance. `publishers
revoke` is append-only by design, but nothing enforces that it is the only way to remove a key.

**Fleet impact:** fleet-wide. Every instance that pinned the removed key keeps trusting it forever;
no instance can observe that the store meant to retire it, because the retirement left no tombstone.

**Suggested fix:** fail validation when a key present in the committed history disappears without a
matching `revokedKeys`/`revokedAt` entry; keep `revokedKeys` monotonic across builds.

---

### S-8 — LOW: out-of-window keys are overridable, revocation is not, and the docs imply parity

`SignatureKeyOutsideValidity` is in `TrustIssueCodes` (`ModulePackageInstaller.cs:44–49`), so
`--allow-unverified` plus `Modules:Store:AllowUnverified` will install a package whose key the store
currently does not consider valid. `SignatureKeyRevoked` is blocking with no override. Treating a
lapsed key as a "downgrade to unverified" is defensible, but `docs/modules/MODULE_STORE.md` says such
a key "cannot verify a package" without mentioning the override.

---

### S-9 — INFORMATIONAL: documentation overstates the enforced chain

- `DotNetCloud.ModuleStore/docs/KEY_MANAGEMENT.md` (intro): _"A package signature is only accepted
  when its key id is registered **and** the catalogue lists it."_ The client accepts a
  registry-approved key with no catalogue entry at all — that is exactly the sideload path that makes
  S-3 reachable.
- `docs/modules/MODULE_STORE.md` (revocation section) says a key in `revokedKeys` "is refused … even
  when it is also pinned". True for publisher keys **while the registry is reachable**; not true for
  the store key itself (S-2), and not true while the store is unreachable (S-4).

---

### S-10 — INFORMATIONAL: pins are never validated at startup or compared with the registry

`GetEffectiveTrustedKeys` only trims. A truncated or mistyped base64 pin fails with the same
"signature does not verify" message as an untrusted key — a foot-gun already called out in
`docs/admin/server/HANDOFF_0.7.4_REDEPLOY.md`. Validating each pin at startup (base64, 32 bytes) and
warning when a pin's key material differs from the signed registry entry for the same key id would
turn a silent configuration error into one log line.

---

### S-11 — INFORMATIONAL: verify-then-extract window

`InstallAsync` verifies, stops the running module, provisions the data store, and extracts later
(`ModulePackageVerifier.ExtractAsync`). A process with write access to the staged package could swap
bytes between the hash check and extraction. That requires local write access (already a host
compromise), so informational only; re-hashing immediately before extraction, or extracting from a
handle opened during verification, closes it.

---

### S-12 — INFORMATIONAL: clock-skew policy differs between store and client

The store's `StoreSigning.VerifyDetached` allows ±1 day of validity-window slack; the client's
`ModuleStorePublisherRegistry.IsWithinValidity` has none. A version published inside that slack is
refused by instances — an availability/documentation issue, not a security one.

---

### S-13 — MEDIUM: self-service publisher onboarding is not connected to the signed registry by a defined control

**Facts (store):** `PublisherService.CreateAsync` lets any Member with a fresh TOTP check register an
arbitrary non-reserved publisher id and public key. `PublisherService.VerifyAsync` checks a DNS TXT
record or `raw.githubusercontent.com/<target>/HEAD/.dncstore-verification`, then sets
`publisher.Verified = true` **itself** — no administrator approves it, and the GitHub proof only
requires control of _some_ repository, not one tied to the publisher id or domain.
`PublisherRegistryProvider` merges `Verified` DB publishers into the registry used for in-app review
checks; it never writes `publishers.json`, and no workflow or CLI command exports DB publishers into
it (`publishers add` is a manual CLI; `build-index.yml` and `publish-module.yml` only sign the
committed file).

**Why it matters:** the fleet-wide anchor is gated by _whoever commits `publishers.json`_, not by any
recorded ownership proof. Three consequences:

1. **Today's gate is implicit.** Nothing states that a registry PR/commit is the admission decision,
   and nothing requires the added key to have an ownership record at all — a registry entry with
   `"verified": false` is still approved by every instance (community tier).
2. **The docs already describe the collapsed version.** `docs/user/publisher-onboarding.md` §4 says a
   verified publisher's keys are trusted "before the signed `publishers.json` is updated by CI",
   implying CI syncs app-verified keys into the anchor. If that sync is implemented as described,
   `TrustStoreApprovedKeys = true` degrades to "anyone who can publish a DNS TXT record or a GitHub
   file can obtain a store-approved key" — any public registrant could sign a package that instances
   accept with no unverified flag.
3. **Review and client trust diverge.** The app reviews against `signed ∪ verified-DB`, while
   publication and clients require `signed` only: a submission can pass review and then fail CI, and
   a key added to the file can have passed no proof at all.

**Suggested fix:**

- Write the admission rule down as a control: _a key enters `publishers.json` only through a reviewed
  PR that cites the ownership evidence; app verification alone is not admission._
- **Decided 2026-12-08: `verified` is mandatory for any publisher that lists keys** (§9). Enforce it in
  the schema and in `StoreValidator` so CI refuses a registry that adds an unproven key; there is no
  allow-list.
- If a DB → file sync is ever built, gate it on proof **and** human approval, and flip
  `TrustStoreApprovedKeys` to opt-in at the same time.
- Client side: show `verified` separately from "store-approved" in review/CLI output so an
  administrator can see that approval is not identity verification (pairs with S-3).

---

### S-14 — LOW (local): rollback promotes a retained version without re-verifying it

`ModulePackageInstaller.RollbackAsync` (`:693+`) checks the retained manifest, refuses a **yanked**
version (F16), and then `layout.PromotePrevious(...)` makes that directory live. It never re-checks
the retained bytes against the install receipt's `Sha256`, and never consults the registry for the key
that signed them. Consequences: (a) a version whose signing key was revoked _after_ install can still
be restored — revocation is only applied at install time; (b) anything that can write to the module's
`previous` directory (a module process runs as the same OS user) can have tampered bytes promoted by
an administrator rollback.

**Suggested fix:** record a hash of the retained tree (or keep the cached `.dncpkg`) at install and
re-verify before promotion, and reuse the install-time revocation/validity check for the key that
signed the retained version.

---

### S-15 — LOW/MEDIUM (admin): backup restore is an unverified module install path

`BackupService` archives the configured data directory, which contains `<data>/modules/<id>/`, and
`RestoreAsync` copies it back (`BackupService.cs:124–134`). Restored module binaries therefore go live
with no signature check, and the database restore rewrites `InstalledModules` rows including
`SignedByKeyId` and `TrustTier`. A tampered, stale or third-party-supplied backup is a complete bypass
of the signing chain — it can re-introduce a yanked version, a revoked key's build, or arbitrary
binaries.

**Precondition:** an administrator restores a backup. Backups are exactly the artefact that travels
between hosts and storage tiers, so "the admin chose the file" is weaker than it looks.

**Suggested fix:** after a restore, mark store-tier modules `Unverified`/`RestartPending` and refuse to
start them until a post-restore pass re-checks receipts against the catalogue and registry (or re-verifies
cached packages).

---

### S-16 — MEDIUM (opsec, store repo): key-management docs publish the location of a private-key copy

`DotNetCloud.ModuleStore/docs/KEY_MANAGEMENT.md` names a specific host as holding a second copy of the
store signing key — `Second signing host | mint22, ~/.keys/store-2027.key.json (mode 600 …)` — and
repeats it in §8 ("the working copy on the `mint22` development server").
`docs/admin/disaster-recovery.md` additionally names internal infrastructure
(`hyperdrive.kimball.home (192.168.0.106)`, `portal6`).

This is the class of disclosure the sandbox plan §3.5 forbids, and here it is directly security-relevant:
it tells an attacker which machine and path hold the store private seed. **Reported only** — the text is
already in the store repository's history; whether to rewrite it is the owner's decision.

**Suggested fix:** describe the copies generically ("one offline copy, one CI secret") and keep host
and path specifics in the operator's vault; scrub the current text as a separate change.

---

## 4. Controls verified as sound

- **Ed25519 handling** (`Ed25519Signature.cs`): raw 32-byte keys / 64-byte signatures enforced, base64
  parse guarded, `Algorithm` only used to _reject_, never to select; keys are never taken from a feed
  or index.
- **Digest binding everywhere**: index, registry and package verify SHA-256 of the exact served bytes
  before the Ed25519 check; downloads are re-hashed and re-sized against the signed index.
- **Revocation precedence**: `verificationKeys` drops revoked and out-of-window key ids even when
  pinned, and `SignatureKeyRevoked` is blocking, not overridable. A local pin cannot resurrect a
  store-revoked key while the registry is reachable.
- **Fail-closed registry**: no registry ⇒ pinned keys only (`ModulePackageInstaller.GetPublisherRegistryForAsync`).
- **Trust cannot be steered by the store**: `TrustedKeys` is config-only; the admin store-URL override
  cannot alter pins (`ModuleStoreSettingsProvider` remarks); `TrustStoreApprovedKeys = false` still
  enforces revocation.
- **Store-side binding and append-only publication**: key → publisher binding (`StorePolicy.cs:384–408`),
  key-id reuse with different material refused, `official ⇒ verified` required, index/yank
  append-only guards, `verify-index` + `verify-publishers` gates in every workflow, signing only on
  `main`, private key only from a secret, secret scanning in `validate.yml`.
- **CI trust boundary**: no workflow signs untrusted PR content; `publish-module.yml` operates on the
  `main` checkout and re-checks the approved SHA-256 before writing bytes.
- **Path safety**: every index-supplied path goes through `ModuleStorePaths` containment checks;
  download URLs are restricted to the index origin (plus explicit `DownloadOrigins`), `..` refused.
- **Negative tests exist** for: untrusted key, store-approved key, approval disabled, revoked key
  (including override attempts), out-of-window key, tampered package, `publishers.json` wrong file
  name / tampered / replayed / trusted-key mismatch, index signed by an untrusted key.

---

## 5. Test coverage gaps (matching the findings)

- ☐ No test that a tampered **registry/index cache on disk** is rejected (S-1) — the current tests
  cover tampering of the _network_ fetch only.
- ☐ No test for a store-published `revokedKeys` entry naming the **index signing key** (S-2).
- ☐ No test that a package signed by publisher A but declaring publisher B is refused/downgraded (S-3).
- ☐ No cold-cache replay test for a validly signed older index/registry (S-4).
- ☐ No test that an `index.json.sig` with a foreign `file` field is refused (S-5).
- ☐ No registry test for `official && !verified` (S-6) or for a key silently removed without revoke (S-7).
- ☐ No CI/validator assertion that a newly added registry key has an ownership record, and no test
  for the self-service-verified-but-unpublished key case (S-13).
- ☐ No test that rollback re-verifies retained bytes or refuses a version whose key was later revoked
  (S-14).
- ☐ No test that a restored data directory cannot start a store-tier module before re-verification
  (S-15).

---

## 6. Recommended order of work

| Priority | Item                                                                                                              | Effort |
| -------- | ----------------------------------------------------------------------------------------------------------------- | ------ |
| P1       | S-1 — re-verify signatures on cache read (or MAC the cache)                                                       | S      |
| P1       | S-2 — honour the verified registry's `revokedKeys` for index/registry key ids                                     | M      |
| P1       | S-4 — `MinCatalogueGeneratedAt` pin; bounded trust extension when the store is unreachable                        | M      |
| P2       | S-3 — bind manifest publisher to the registry key owner; derive tier from the verifying key                       | S      |
| P2       | F1 — publish the fleet revocation SLA (TTL cap, failure behaviour) and a pin-distribution and drift policy (§2.1) | M      |
| P3       | S-5, S-6, S-7 — symmetry/hardening in client parse and store validator                                            | S      |
| P3       | S-8…S-12 — documentation corrections and startup pin validation                                                   | S      |

---

## 7. Remediation ownership by repository

Yes — both repositories need work, but asymmetrically. Most code fixes land in `DotNetCloud` (the
client is where verification decisions are made; the store already enforces the stricter rules).
`ModuleStore` now owns two code changes — the registry tombstone rule (S-7) and the mandatory
`verified` rule with its schema/validator/CLI changes (S-13, §9) — plus documentation and runbook
updates, and one operational step (publishing store-key revocations) that the S-2 client fix depends
on.

The implementation plan — workstreams, release sequencing, tests and effort — is
`docs/security/SIGNING_KEY_TRUST_CHAIN_REMEDIATION_PLAN.md`.

| Finding | `DotNetCloud` (client)                                                                     | `DotNetCloud.ModuleStore`                                                                                            | Coordination                                         |
| ------- | ------------------------------------------------------------------------------------------ | -------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------- |
| S-1     | Re-verify on cache read; cache the signed byte pairs (`RemoteModuleIndexStoreService`)     | none                                                                                                                 | none — no wire change                                |
| S-2     | Apply the verified `revokedKeys` to the index/registry signing key                         | Process: publish the retired store key via `publishers revoke` + `sign-publishers`; update `KEY_MANAGEMENT.md` §4–§5 | store can publish today (schema already supports it) |
| S-3     | Compare the approved key's owner publisher with `manifest.publisher.id`; tier from key     | none — already enforced (`StorePolicy.cs:384–408`)                                                                   | none                                                 |
| S-4     | `Modules:Store:MinCatalogueGeneratedAt` + bounded trust extension; persist high-water mark | none required; document the "never publish backwards" requirement if not already covered                             | deployment config + docs                             |
| S-5     | Add the `file == "index.json"` assertion                                                   | none — already writes the correct `file` field                                                                       | none                                                 |
| S-6     | Reject `official && !verified` in registry parse                                           | none — already rejected by `StoreValidator`                                                                          | none                                                 |
| S-7     | none — client already consumes `revokedKeys` correctly                                     | **Code:** tombstone / monotonic-history check in `StoreValidator` and the `publishers` CLI; CI gate                  | store-only                                           |
| S-8     | `docs/modules/MODULE_STORE.md`; optional: keep or drop the out-of-window override          | `docs/KEY_MANAGEMENT.md`                                                                                             | docs only                                            |
| S-9     | `docs/modules/MODULE_STORE.md` and the client-facing revocation wording                    | `docs/KEY_MANAGEMENT.md` intro                                                                                       | docs only                                            |
| S-10    | Validate pins at startup; warn when a pin drifts from the registry entry for that key id   | none                                                                                                                 | none                                                 |
| S-11    | Re-hash immediately before extraction, or extract from the verified handle                 | none                                                                                                                 | none                                                 |
| S-12    | Accept bounded skew in `IsWithinValidity` (client clocks are not authoritative)            | Optional: narrow the ±1 day slack in `StoreSigning.VerifyDetached`                                                   | both sides must agree on the tolerance               |
| F1      | Deployment docs: revocation SLA, pin distribution, drift detection                         | Rotation runbook (`policy/REVOCATION_RUNBOOK.md`, `KEY_MANAGEMENT.md`)                                               | docs + config management                             |

Notes:

- **S-14 and S-15 are client-only** (`ModulePackageInstaller.RollbackAsync`, `BackupService`); no
  store change is involved.
- **S-16 is store-docs-only**, and the existing git history is an owner decision, not something to
  rewrite as part of a fix.
- **S-13 splits the same way:** `DotNetCloud` only displays `verified` separately from
  "store-approved"; `ModuleStore` carries the real work (validator evidence rule plus the written
  admission policy in `docs/admin/administration.md` / `docs/KEY_MANAGEMENT.md`), and that policy must
  be decided **before** any DB → registry sync is built.
- **No wire-format or schema change is required for any finding.** `revokedKeys`, `revokedAt` and the
  per-key validity window already exist in `publishers.json` and are already parsed by the client.
- **Ordering constraint for S-2:** the client change only has an effect once the registry actually
  names the retired store key. Publish the revocation first (store), then ship the client; instances
  that upgrade afterwards pick it up on their next refresh (≤ one `IndexCacheTtl`).
- **Test ownership follows the fix:** `tests/DotNetCloud.Core.Server.Tests/Packaging/*` and
  `tests/DotNetCloud.Core.Packaging.Tests/*` for S-1…S-6, S-10, S-11; store
  `tests/DotNetCloud.ModuleStore.Tools.Tests/*` for S-7 (and S-12 if the store slack changes).

---

## 8. Items not verified in this review

These are adjacent to the signing chain, or could not be settled from the code alone. They are listed
because they are where the current assumptions could fail without anyone noticing.

1. **Workflow-dispatch authority (store).** `publish-module.yml` trusts its payload
   (`packageUrl`, `packageSha256`, `signatureUrl`) and publishes whatever those URLs serve once the
   hash matches the payload's own claim; it does not re-check a review decision. Whoever holds
   `Publish__WorkflowToken` is a publication authority. Verify token scope/rotation, that it can
   dispatch no other workflow, and whether a dispatch can succeed with no approved decision record.
2. **The scanning gate (store).** Confirm that a missing or failed mandatory scan is a hard block in
   `ReviewService`/`PublicationService`, not a checklist warning.
3. **Verifier supply chain.** Both repos use BouncyCastle for Ed25519 (`Directory.Packages.props`).
   Confirm the pinned version is advisory-clean and restored from the same feed in offline installs.
4. **HTTP handler configuration (client).** `ModuleStoreServiceFactory` only consumes the named
   `"ModuleStore"` client. Confirm the handler has no custom certificate-validation callback, and that
   redirects cannot leave the allowed origins (the origin check runs on the URL before the request).
5. **Store repository access control.** The fleet anchor is a commit to `publishers.json`. Verify branch
   protection on `main`, required reviewers for `publishers.json`/`index/`, account 2FA, and that no
   CI secret is reachable from a pull-request-triggered workflow (none trigger on PRs today — confirm
   that stays true).
6. **Cross-repo compatibility test.** Nothing currently runs the client verifier against the
   _published_ artefacts. A scheduled job fetching `modules.dotnetcloud.net` index/`.sig`,
   `publishers.json`/`.sig` and one package, then running `ModuleStoreIndexReader`,
   `ModuleStorePublisherRegistryReader` and `ModulePackageVerifier`, would turn a `store-2026`/
   `store-2027`-class mistake into a red build instead of a support ticket.
7. **Core self-update chain.** `GitHubUpdateService`/`UpdateController` and the updater client are a
   separate trust chain (GitHub release assets, `.sha256` files). Not reviewed here; if instances
   install core binaries from it, it deserves the same treatment the module store already has.
8. **Clock-source consistency.** The installer evaluates key windows with `DateTimeOffset.UtcNow`
   while the store client uses the injected `TimeProvider`; tests and operators with skewed clocks see
   different answers. Minor, but it makes validity windows harder to test.
9. **`ModuleDevDeployService`** exists in `Core.Server/Packaging` but has no registration or endpoint
   in `Core.Server` on this revision. Confirm it is not wired in another host before release.

---

## 9. Decision record — `verified` is mandatory for keys in `publishers.json`

**Decided 2026-12-08 (owner).** A publisher may appear in the signed registry with keys **only if it
is verified**. An unverified publisher may still exist in the store app (to hold drafts and
submissions), but it must never contribute an approved key. This closes the S-13 collapse risk:
`TrustStoreApprovedKeys = true` becomes "signed by a publisher with an ownership proof" instead of
"signed by anyone with a store account".

### 9.1 Rule

- `publishers[].keys` may be non-empty only when `publishers[].verified == true`; `official` continues
  to imply `verified` (both directions are already partially checked).
- A publisher that has not completed its proof can submit but cannot publish: its packages are signed
  with a key the registry does not list, so CI validation fails regardless of this rule.
- The only supported way to trust an unverified key is a local pin (`Modules:Store:TrustedKeys`) — a
  per-instance, operator-owned decision, never a store-side grant.

### 9.2 Store changes (authoritative)

| Item      | Change                                                                                                                                                                                                                                                                                                                                                                       |
| --------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Schema    | `schemas/publishers.schema.json`: `verified` becomes required for a keyed publisher. Expressible in draft 2020-12 without a new field: `allOf: [{ if: { required: ["keys"], properties: { keys: { minItems: 1 } } }, then: { required: ["verified"], properties: { verified: { const: true } } } }]`. `additionalProperties: false` already prevents ad-hoc evidence fields. |
| Validator | `StoreValidator.ValidateRegistry`: explicit rule (schema errors alone are opaque) — "publisher 'X' lists signing keys but is not verified; complete the ownership proof and re-register it". Keep the existing converse check (`verified` with no keys).                                                                                                                     |
| CLI       | `PublisherRegistryService.AddKey` currently copies `existing?.Verified ?? false`, so a new publisher's key is always unverified. Make `publishers add` refuse a keyed add for an unverified publisher, and add an explicit `--verified` path whose evidence reference is recorded in the PR/audit — never inferred.                                                          |
| CI        | No workflow change needed: `validate`, `build`, `sign-publishers` and `verify-publishers` all call the validator, so the gate becomes effective where the registry is signed.                                                                                                                                                                                                |
| Store app | `PublisherRegistryProvider` already merges only `Verified` rows, so review-time checks and the published anchor converge. Surface in `/dashboard/publishers` that publishing requires the proof (an unverified publisher's submission can never be published).                                                                                                               |
| Docs      | `KEY_MANAGEMENT.md` §3, `admin/administration.md`, `SUBMISSION.md` §4 and `user/publisher-onboarding.md` §4 — including removing the "CI updates `publishers.json` from verified keys" wording, which describes a sync that does not exist.                                                                                                                                  |

### 9.3 Migration and sequencing

The currently published registry violates the rule: `net.llabmik` lists `net-llabmik-2026` with
`"verified": false`. Therefore:

1. **Ship the rule together with a compliant registry.** Either complete the ownership proof for
   `net.llabmik` and set `verified: true`, or remove the key. Removal makes every version signed only
   by it untrusted on instances that do not pin it, so verification is the safer path. CI must be
   green on the merge that introduces the rule.
2. **Client enforcement second.** `ModuleStorePublisherRegistryReader.Validate` should reject a
   document that lists keys for an unverified publisher. Because a rejected document disables _all_
   store approval (fail-closed, same policy as duplicate key ids), ship the client check only after
   the cleaned registry is published — otherwise the first refresh after the client update loses
   store-approved trust across the fleet.
3. **No client config flag.** A switch that relaxes the rule would recreate S-13; the publish-then-ship
   order above is the rollout mechanism.

### 9.4 What this does and does not buy

- **Does:** removes the "self-registered key becomes fleet-approved" path; makes the registry's
  `verified` flag load-bearing; aligns the app's review-time trust set with the published anchor; and
  reduces a compromised store _account_ to the impact of a compromised domain/repository control.
- **Does not** make `verified` a DotNetCloud review. The proof is self-service (DNS TXT or a GitHub
  file), so "verified" means "controls the claimed identity". If vetted status is required later, add
  an administrator sign-off on the verification record — as a separate control.
- **Does not** fix S-3 (a verified publisher's key is still not bound to the module id it signs on the
  client), nor S-2/S-4. It makes the registry more load-bearing, so those gain importance rather than
  being resolved.

### 9.5 Tests to add

- ☐ Schema/validator: a registry with a keyed unverified publisher is rejected (store tools tests).
- ☐ CLI: `publishers add` for an unverified publisher fails with the actionable message.
- ☐ Client: `ModuleStorePublisherRegistryReader.Validate` rejects a keyed unverified publisher, and the
  installer therefore never reports `store-approved` for one.
- ☐ End-to-end: a registry produced by the store validates on the client against the current pin
  (ties to §8 item 6).

---

## 10. Conclusion

The signing-key chain is cryptographically sound and the store side enforces the publisher-key
binding that the client currently does not. The material risks are (a) a cache directory that is
inside the same-service-account trust boundary and is consumed without signature re-verification
(S-1), (b) a compromised store key that the signed registry cannot help revoke fleet-wide (S-2),
and (c) a sideload path that displays publisher identity and catalogue tier without binding either to
the key that actually verified the bytes (S-3). Fixing S-1 and S-2 first preserves the "pinned key is
the root of trust" property the rest of the design depends on.

Under the intended one-store/many-instances model (§2.1), **S-2 is the most consequential gap**: it
is the only finding that an individual operator cannot remediate on their own host, and S-4's cold
start is a recurring condition rather than a corner case. Both should be treated as fleet-level
controls, not per-instance hardening.

Finally, the anchor's _membership_ rule deserves the same scrutiny as its cryptography (S-13):
self-service onboarding is fine for submissions, but "store-approved" must not become a synonym for
"self-registered" — that distinction only survives if the registry-commit gate stays explicit and
app verification never feeds the signed file automatically.
