# Admin Email Notifications — Plan

**Status:** ✓ Implemented (Phases A–I code + tests) — live SMTP verification partially done (test email + deleted-user mail confirmed live, 2027-01-01; remaining items in Phase H)
**Date:** 2027-01-01
**Branch:** `feat/email-admin-new-user` — Phases A–F of this plan
**Author:** planning session (no code written yet)

## Goal

Let the core server email **administrator accounts** when notable things happen in the
platform (a new user registers, a backup fails, the database goes down, a module is installed,
…).

- **All SMTP configuration comes from the Admin Settings UI** (server address, port, security,
  username, password, From address/name, base URL). Nothing is hardcoded and no `appsettings.json`
  / `Smtp:` configuration section is required.
- **One master checkbox** enables/disables the whole feature (default **off**), because most
  DotNetCloud installs have no mail account to send from. When it is off, every event is a silent
  no-op.
- Works on any install once an admin fills in the SMTP details and ticks the checkbox.

## Non-goals

- ❌ User-facing notification emails (bell, push, per-user digest) — that is the separate
  `NullEmailChannel` slot in `NotificationFanOutDispatcher`. Admin emails are a distinct,
  targeted channel; this plan does not implement the user email channel.
- ❌ Per-user email preferences / opt-out.
- ❌ Replacing the Email module (per-user IMAP/SMTP mailboxes).
- ❌ Digest / batching mail (one mail per event per recipient in v1; dedupe window only).
- ❌ Outbound mail retry across server restarts (the queue is in-memory, bounded; failures are
  logged at `Warning`/`Error` level, audit-logged).
- ❌ Requiring `appsettings.json` / `Smtp:` secrets — the admin settings are the source of truth
  for SMTP once saved; the legacy `Smtp:` config section only remains as the fallback when no
  `AdminEmail:*` settings are stored (unified SMTP source — see Phase C).

## What exists today (research summary)

| Concern                | Today                                                                                                                                                                                                                                                                                                                                  |
| ---------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Transactional email    | `ITransactionalEmailSender` → `SmtpEmailSender` (`Core.Auth/Services`), MailKit, **scoped**, config-file only (`Smtp` section in `SmtpOptions`). No-ops with a warning when `Smtp:Host` is blank. Used only by `AuthService` (confirm-email — currently disabled because `RequireConfirmedEmail = false` — and password reset).        |
| Admin settings storage | `SystemSetting` rows via `IAdminSettingsService` (`dotnetcloud.core` module), REST `api/v1/core/admin/settings` (`AdminController`, `RequireAdmin`), UI at `/admin/settings` and card pages (`/admin/chat`, `/admin/collabora`, `/admin/backup`, …). No validation beyond `IsFixedSetting` + demo/closed mutual exclusion. No caching. |
| Secret storage         | `SystemSetting` values are **plaintext** — `UpsertSystemSettingDto.IsSensitive` is accepted and dropped. Real secret protection is `IModuleSettingCipher` (DataProtection, purpose `DotNetCloud.ModuleSettings.Secret` + module id), registered singleton in `SupervisorServiceExtensions`.                                            |
| Admin nav              | `AdminNavCatalog.Items` (`src/UI/DotNetCloud.UI.Web/Services/AdminNavCatalog.cs`) — single edit point; sorted A→Z; `MaterialIcon` required (`MaterialSvgIcons.cs`).                                                                                                                                                                    |
| Event bus              | `IEventBus` in-process (`InProcessEventBus`), handlers must be explicitly subscribed from an `IHostedService` (pattern: `NotificationEventSubscriber`). `UserCreatedEvent`, `UserDeletedEvent` exist and are published.                                                                                                                |
| Events missing         | Backup success/failure (`BackupHostedService` has a `// Notification sending would go here` TODO), module install/upgrade/uninstall (audit only), DB outage (`DatabaseConnectivityState.AvailabilityChanged` exists, no subscriber), module process crash (`ProcessSupervisor` logs only).                                             |
| Admin recipients       | `SystemRoleNames.Administrator = "Administrator"`; no "list admins" service yet — use `UserManager<ApplicationUser>.GetUsersInRoleAsync(...)` or the `UserRoles`+`Roles` join used in `UserManagementService.ListUsersAsync`. `ApplicationUser.Email` may be null for some admins; `EmailConfirmed` is optional system-wide.           |
| Background jobs        | Pattern: `BackgroundService` + `PeriodicTimer` + `IServiceScopeFactory` + `IBackgroundServiceTracker` (see `AuditLogPurgeHostedService`). Queue pattern: bounded `Channel<T>` worker (see `UserContentProvisioningDispatcher`).                                                                                                        |

## Configuration model

All keys live in module `dotnetcloud.core` (constants added to `SystemSettingKeys` with the
standard `Module / Type / Default / Effect` XML docs), seeded in
`DbInitializer.SeedSystemSettingsAsync`.

| Key                          | Type   | Default       | Notes                                                                                                                                                                                                                         |
| ---------------------------- | ------ | ------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `AdminEmail:Enabled`         | bool   | `false`       | Master switch. Off ⇒ every send is a no-op (debug log only).                                                                                                                                                                  |
| `AdminEmail:Host`            | string | `""`          | SMTP hostname. Required when enabled.                                                                                                                                                                                         |
| `AdminEmail:Port`            | int    | `587`         | 1–65535.                                                                                                                                                                                                                      |
| `AdminEmail:Security`        | string | `StartTls`    | `StartTls` \| `SslOnConnect` \| `None` (maps to MailKit `SecureSocketOptions`). `None` is only allowed when `Username` is empty.                                                                                              |
| `AdminEmail:Username`        | string | `""`          | Empty = no SMTP AUTH (relay with trusted IP).                                                                                                                                                                                 |
| `AdminEmail:Password`        | string | `""`          | **Encrypted at rest** with `IModuleSettingCipher.Protect("dotnetcloud.core", …)`. Write-only: never returned to the browser, never logged. Blank on save = keep existing. **Fixed row** — not editable via `/admin/settings`. |
| `AdminEmail:FromAddress`     | string | `""`          | Required when enabled; validated as an email address; `Reply-To` is set to this address.                                                                                                                                      |
| `AdminEmail:FromName`        | string | `DotNetCloud` | Display name.                                                                                                                                                                                                                 |
| `AdminEmail:BaseUrl`         | string | `""`          | Public URL for links in mails. Empty ⇒ falls back to `SmtpOptions.BaseUrl` (config), then blank (links omitted).                                                                                                              |
| `AdminEmail:NotifySecurity`  | bool   | `true`        | Group toggle — security & access events.                                                                                                                                                                                      |
| `AdminEmail:NotifyUsers`     | bool   | `true`        | Group toggle — user lifecycle events.                                                                                                                                                                                         |
| `AdminEmail:NotifyModules`   | bool   | `true`        | Group toggle — module / store events.                                                                                                                                                                                         |
| `AdminEmail:NotifySystem`    | bool   | `true`        | Group toggle — backup, DB, restart, OIDC rotation.                                                                                                                                                                            |
| `AdminEmail:ExtraRecipients` | string | `""`          | Optional comma-separated extra addresses (e.g. a shared mailbox like `help@dotnetcloud.net`). Validated email addresses, deduped against admin addresses.                                                                     |

**Secret handling.** `AdminEmail:Password` is stored in the row but written/read through
`IModuleSettingCipher` (the same DataProtection ring the module settings plane uses).
The effective-settings DTO exposes only `HasPassword`; the admin UI shows a blank password field
with "stored — leave blank to keep" (the `Collabora:TokenSigningKey` pattern).
The row is **fixed**: `SystemSettingKeys.IsFixedSetting` rejects generic `PUT`/`DELETE`
(400 `SETTING_FIXED`), and the generic `GET /api/v1/core/admin/settings` list masks/omits it so
the ciphertext never reaches the browser. Only the dedicated email-notifications endpoint writes
it.

**Recipients.** Every active user in the `Administrator` role with a non-empty `Email` —
`EmailConfirmed` is **not** required — plus `AdminEmail:ExtraRecipients`. The last successful
recipient list is kept in memory (singleton) and used when the database cannot be read, so the
"database unavailable" mail still has recipients while the DB is down.

**Dedupe and flood cap.** Bursty events (database outage/recovery, repeated failures) use a
fixed 15-minute dedupe window per event type (code constant, not a setting). One-off events (new
user, user deleted, backup result) bypass the window but are capped: at most **10 emails per
event type per hour per install**; further occurrences inside the hour collapse into one summary
mail ("N more occurrences of …"). Demo-user registrations (`UserCreatedEvent.IsDemoUser`) are
skipped entirely.

**Effective settings DTO** (`AdminEmailSettingsDto`, returned by the API):

```
Enabled, Host, Port, Security, Username, HasPassword,
FromAddress, FromName, BaseUrl,
NotifySecurity, NotifyUsers, NotifyModules, NotifySystem,
ExtraRecipients,
IsConfigured,        // SMTP ready: Host && FromAddress && (Username empty || HasPassword)
LastTest,            // { AttemptedAtUtc, Success, Message } in-memory, resets on restart
LastSendError        // { AtUtc, EventKey, ErrorType } in-memory — page pill, resets on restart
```

Sending requires `Enabled && IsConfigured`; the **Send test email** button only requires
`IsConfigured`, so SMTP can be verified before the master switch is turned on.

## Architecture

```mermaid
flowchart LR
    subgraph Producers
        A1[UserCreatedEvent / UserDeletedEvent]
        A2[Core.Server hooks:<br/>backup, DB state, module install,<br/>user management, restart, OIDC rotation]
    end

    A1 --> S[AdminEmailEventSubscriber<br/>IEventHandler T + hosted subscribe]
    A2 --> D[IAdminEmailDispatcher<br/>EnqueueAsync event key + facts]
    S --> D

    D --> Q[(Bounded Channel<br/>in-memory)]
    Q --> W[AdminEmailDispatcherHostedService<br/>1-2 workers, retry x3 backoff]

    W --> P[AdminEmailSettingsProvider<br/>IMemoryCache 30s + cipher unprotect]
    P --> DB[(SystemSettings<br/>dotnetcloud.core)]
    W --> R[AdminEmailRecipientResolver<br/>Administrator role + IsActive + Email<br/>+ ExtraRecipients, deduped]
    W --> T[AdminEmailTemplateRenderer<br/>HTML-encoded, BaseUrl links]
    T --> X[AdminEmailSender<br/>MailKit SmtpClient, per-recipient]

    UI[/Admin UI /admin/email-notifications/] -->|GET/PUT/test| C[AdminEmailNotificationsController<br/>RequireAdmin + audit]
    C --> P
    C -->|test mail| D
```

**Pipeline behaviour**

1. A producer calls `IAdminEmailDispatcher.EnqueueAsync(eventKey, group, title, summary, detailRows, actionUrl?)`.
   Enqueue is **non-blocking** and never throws into the caller (fire-and-forget into the channel);
   a full channel drops the newest message with a `Warning` (at most one audit entry per
   15-minute window).
2. The worker checks, in order: master switch on, event group toggle on, `IsConfigured`,
   flood cap (10 per event type per hour — extras collapse into one summary mail), dedupe window
   (fixed 15 min per `eventKey`, bursty events only — one-off events bypass the window).
3. Recipients are resolved fresh per send: active users in the `Administrator` role with a
   non-empty `Email`, plus `ExtraRecipients`, case-insensitively de-duplicated. If the database
   read throws (DB outage), the worker uses the last-known recipient list cached in a singleton.
4. One message per recipient (no shared `To:`/`Bcc:` list — admin addresses are not disclosed to
   each other).
5. Failure ⇒ retry 3× with a due time (5 s / 30 s / 2 min) — the worker does not sleep, so other
   queued events keep moving — with a 10 s SMTP connect timeout. After the last attempt:
   - log at `Error` and write one audit entry with the event key + exception type only (never
     addresses or bodies — see Security);
   - send a `SystemAlert` in-app notification to each admin via `INotificationService` (in-app
     only — never an email, so a failing mail path cannot loop); wrapped in try/catch because the
     database may be down;
   - record `LastSendError` for the admin page pill and the `/admin/system` block.
6. Each mail is plain HTML from one shared layout: organisation name (`organizationName` from
   config) as the header, event title, summary, detail key/value table, optional
   "Open in DotNetCloud" button, text footer "Sent by DotNetCloud to administrator accounts".
   No logo, no images, no custom colours.

## Delivery mechanics (reuse, don't reinvent)

| Need                  | Approach                                                                                                                                                                                                                                                                                                           |
| --------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Settings read + cache | `AdminEmailSettingsProvider` (scoped) — `IAdminSettingsService` + `IMemoryCache` 30 s (same pattern as `MfaSetupRequiredMiddleware`); invalidate on save. Keeps the last good settings in memory and falls back to them when the DB read throws (DB-outage path).                                                  |
| Secret                | `IModuleSettingCipher` (singleton already registered in `SupervisorServiceExtensions.cs`).                                                                                                                                                                                                                         |
| Queue + worker        | Bounded `Channel<AdminEmailMessage>` (capacity ~500, `FullMode.DropWrite`) + `AdminEmailDispatcherHostedService` (`BackgroundService`, `IBackgroundServiceTracker` for `/admin/system` status). Retries are due-time scheduled (no sleeping in the worker); 10 s SMTP connect timeout.                             |
| Recipients            | New `IAdminEmailRecipientResolver` using `UserManager<ApplicationUser>` (`GetUsersInRoleAsync`) in a scope; filter `IsActive && !string.IsNullOrWhiteSpace(Email)`. Singleton cache of the last resolved list, used when the DB read throws.                                                                       |
| Template              | `AdminEmailTemplateRenderer` — static HTML + `System.Net.WebUtility.HtmlEncode` on every dynamic value.                                                                                                                                                                                                            |
| Sending               | MailKit `SmtpClient` (as `SmtpEmailSender`), `SecureSocketOptions` mapped from `AdminEmail:Security`. Abstract behind `IAdminEmailTransport` so tests fake it. **Unified source:** `SmtpEmailSender` resolves from `AdminEmailSettingsProvider` first and falls back to the config-file `Smtp` section when unset. |
| Dedupe                | Fixed-window map keyed by `eventKey` (same idea as `ModuleShareLinkRateLimiter`, `TimeProvider`-based so tests don't sleep).                                                                                                                                                                                       |
| Flood cap             | 10 emails per event type per hour per install; extras collapse into one summary mail. Demo-user registrations skipped.                                                                                                                                                                                             |
| Audit                 | `IAuditLogger.LogAsync` — `AuditAction.Update`, `EntityType = "AdminEmailSettings"`, description `admin-email-setting:<key>` (never the value). Failures: `EntityType = "AdminEmail"`, description `admin-email-failed:<eventKey>:<ExceptionType>`.                                                                |
| Failure surface       | `IBackgroundServiceTracker` run record + in-memory `LastSendError` on the provider → page pill and `/admin/system` (`AdminSystemController.GetSystemStatusAsync` + `SystemPage.razor`).                                                                                                                            |
| Failure bell          | `INotificationService.SendToManyAsync(admins, SystemAlert)` on final failure — in-app only, no email.                                                                                                                                                                                                              |

## Event catalogue

Groups map to the four `Notify*` toggles. "Hook status today" = what already exists in code.

### Group: Users (`NotifyUsers`)

| Event                                          | Source / hook                                                                                                        | Hook status today                              | v1?                |
| ---------------------------------------------- | -------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------- | ------------------ |
| **New user registered**                        | `UserCreatedEvent` (`AuthService.RegisterAsync` publishes it)                                                        | Event exists, no subscriber                    | **✓ v1 (Phase F)** |
| User deleted                                   | `UserDeletedEvent` (`UserManagementService`) — **add `UserName`** (published while `userToDelete` is still in scope) | Event exists, no user name yet; no subscriber  | ✓ v1               |
| User disabled / enabled / admin password reset | `UserManagementController`                                                                                           | Audit only — call dispatcher directly          | ✓ done             |
| Administrator role granted / revoked           | `UserManagementController` role endpoints                                                                            | **Not audited today** (gap) — add audit + hook | ✓ done             |

### Group: Security (`NotifySecurity`)

| Event                                                | Source / hook                                                        | Hook status today                               | v1?     |
| ---------------------------------------------------- | -------------------------------------------------------------------- | ----------------------------------------------- | ------- |
| MFA disabled / backup codes regenerated              | `MfaController`                                                      | Audit only                                      | ✓ done  |
| Repeated login failures (≥N in window)               | Auth login failure paths (`AuthController`, `AuthSessionController`) | Audit per failure; needs a throttled aggregator | ✓ done  |
| OIDC key rotation (manual + automatic)               | `AdminController.RotateOidcKeysAsync` / `OidcKeyRotationService`     | Audit (manual) / log only (auto)                | ✓ done  |
| Admin MFA policy / closed-system / demo-mode toggled | `AdminController` settings upsert                                    | Audit only                                      | ✓ done  |

### Group: Modules (`NotifyModules`)

| Event                                 | Source / hook                                                | Hook status today | v1?     |
| ------------------------------------- | ------------------------------------------------------------ | ----------------- | ------- |
| Module installed / upgraded           | `ModulePackageInstaller.InstallAsync` (after `AuditAsync`)   | Audit only        | ✓ done  |
| Package rejected / unverified install | `ModulePackageInstaller` (`ModulePackageVerificationFailed`) | Audit only        | ✓ done  |
| Module uninstalled / rolled back      | `AdminController` / `AdminModuleService`                     | Audit only        | ✓ done  |
| Module process failed / crash-looping | `ProcessSupervisor`                                          | Log only          | ✓ done  |
| Store revocation warning              | `AdminModuleService.ListRevocationWarningsAsync`             | On-demand only    | ✓ done  |

### Group: System (`NotifySystem`)

| Event                               | Source / hook                                                                                      | Hook status today                                      | v1?                |
| ----------------------------------- | -------------------------------------------------------------------------------------------------- | ------------------------------------------------------ | ------------------ |
| Scheduled backup failed / succeeded | `BackupHostedService` (honours existing `Backup:NotifyOnSuccess` / `Backup:NotifyOnFailure` flags) | TODO comment at the success/failure branches, log only | **✓ v1 (Phase F)** |
| Database unavailable / recovered    | `DatabaseConnectivityState.AvailabilityChanged`                                                    | Event exists, no subscriber                            | **✓ v1 (Phase F)** |
| Server restart requested            | `AdminController` (`server-restart-requested` audit)                                               | Audit only                                             | ✓ done  |
| Quota exceeded / module suspended   | `ModuleUsageMonitor`                                                                               | Audit only                                             | ✓ done  |

> v1 (Phase F) was deliberately small: settings + UI + pipeline + **new user registered**
> (+ user deleted) + **backup failure/success** + **DB outage/recovery**.
>
> **Follow-up (2027-01-01):** every remaining catalogue row above is now wired — Security
> (MFA disabled / backup codes / repeated failed sign-ins / OIDC rotation manual + automatic /
> policy changes), Modules (install/upgrade, verification failed, uninstall, rollback, process
> crash, revocation warnings), Users (disable/enable, admin password reset, role change with
> audit) and System (server restart, quota suspension). All four group toggles are rendered.
> Demo-user registrations (`UserCreatedEvent.IsDemoUser`) are skipped. A backup that **throws**
> is emailed too (the `catch` branch, not only `result.Success == false`).

## Admin UI

**New page** `/admin/email-notifications` — `EmailNotifications.razor` + `EmailNotifications.razor.cs`
(markup/directives only; no `@code`, no `<style>`; reuse the shared card classes from `app.css`:
`admin-settings-page`, `settings-grid`, `settings-section`, `form-group`, `hint`, `toggle-row`,
`form-actions` so no `.razor.css` is needed).

- Back link to `/admin/settings?module=dotnetcloud.core` (as on `ChatSettings` / `BackupSettings`).
- **Card 1 — Enable & SMTP server:** `Enabled` toggle; `Host`; `Port`; `Security` select;
  `Username`; `Password` (`type="password"`, blank = keep, with "Clear stored password" checkbox
  shown only when `HasPassword`); `FromAddress`; `FromName`; `BaseUrl`.
  Status pill: _Not configured_ / _Configured_ (+ last test result / last send error; both
  clear when the server restarts — say so in the hint).
  `Reply-To` is derived from `FromAddress` — no separate field.
- **Card 2 — What to notify:** only wired group toggles are shown — in v1 `NotifyUsers` and
  `NotifySystem`; `NotifySecurity` / `NotifyModules` appear once their first event lands.
- **Card 3 — Recipients:** `ExtraRecipients` (comma-separated extra mailboxes; admin accounts
  are always included).
- **Actions:** `Save` (primary), `Send test email` (secondary; enabled when `IsConfigured`,
  even while `Enabled` is off; sends to the logged-in admin's own address only; server-side
  rate-limited 1/min).
- Client-side validation: host required when enabled (no scheme, no whitespace/CR/LF);
  port 1–65535; `FromAddress` + extra recipients must parse as email addresses; `BaseUrl` must be
  an absolute URL; `Security = None` is rejected when a `Username` is set. Errors via
  `_errorMessage` alert + `ToastService.ShowError` (the `ChatSettings.razor.cs` pattern).
- **Nav entry:** add `new("Email Notifications", "/admin/email-notifications", Icon: "forward_to_inbox")`
  to `AdminNavCatalog.Items`; add the 24×24 SVG path to `MaterialSvgIcons.cs` if absent.

## Admin API

New endpoints on `AdminController` (or a sibling `AdminEmailNotificationsController`, same
`[Authorize(Policy = AuthorizationPolicies.RequireAdmin)]`, `api/v1/core/admin/email-notifications`):

| Method | Route                                        | Purpose                                                                                                                                                                                                                                      |
| ------ | -------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `GET`  | `api/v1/core/admin/email-notifications`      | Effective settings DTO (no password).                                                                                                                                                                                                        |
| `PUT`  | `api/v1/core/admin/email-notifications`      | Validate + upsert the `AdminEmail:*` keys in one transaction; encrypt password; blank password = keep; `ClearPassword` flag; audit; invalidate cache.                                                                                        |
| `POST` | `api/v1/core/admin/email-notifications/test` | Send a test mail to the **calling** admin only (no custom target). Requires `IsConfigured` (not `Enabled`). Returns 400 when the calling admin has no email address. Server-side rate limit 1 per minute per admin; returns the test result. |

Error envelope `{ success:false, error:{ code, message } }` as everywhere else.

## Implementation phases

### Phase A — Settings keys & seeding

- ✓ Add `AdminEmail:*` key constants (+ defaults) to `src/Core/DotNetCloud.Core/Constants/SystemSettingKeys.cs`
  with the standard XML docs (`Module / Type / Default / Effect`). No `RateLimitMinutes` key —
  the 15-minute dedupe window is a code constant.
- ✓ Add `AdminEmail:Password` to `SystemSettingKeys.IsFixedSetting` so the generic settings API
  rejects `PUT`/`DELETE` on it (400 `SETTING_FIXED`), and the generic settings list masks/omits
  the row (`AdminSettingsService.ListSettingsAsync` / `Settings.razor`).
- ✓ Seed default rows in `DbInitializer.SeedSystemSettingsAsync` (idempotent — dedup by
  `Module|Key`).

**Done when:** keys exist in `SystemSettingKeys`, seeded rows appear on `/admin/settings`, the
password row is not readable or editable there, existing installs pick them up without a
migration.

### Phase B — Settings provider + secret protection

- ✓ `AdminEmailSettingsProvider` (in `Core.Server/Services/` or `Core.Auth/Services/`):
  reads settings via `IAdminSettingsService`, 30 s `IMemoryCache`, decrypts
  `AdminEmail:Password` through `IModuleSettingCipher` (purpose `"dotnetcloud.core"`),
  exposes `AdminEmailSettings` (immutable model incl. `HasPassword`, `IsConfigured`).
- ✓ Invalidate cache on save (provider exposes `Invalidate()`).
- ✓ Fail-closed: if the cipher is unavailable or decryption throws, treat the password as unset
  and log a warning (no plaintext fallback).
- ✓ Keep the last good settings snapshot in memory; when the DB read throws (DB outage), return
  the snapshot instead of failing the send.

**Done when:** provider unit tests pass (defaults, cache expiry, decrypt, cipher failure).

### Phase C — Sender, queue, dispatcher

- ✓ `IAdminEmailTransport` / `SmtpAdminEmailTransport` (MailKit, `SecureSocketOptions` from
  `AdminEmail:Security`, cancellation, 10 s connect timeout). Validation rejects
  `Security=None` with a non-empty `Username` (no plaintext credentials).
- ✓ `IAdminEmailDispatcher` + `AdminEmailDispatcherHostedService` (bounded channel, retries
  5 s / 30 s / 2 min scheduled by due time — no sleeping in the worker — fixed 15-minute dedupe
  window for bursty events, one-off events bypass the window but are capped at 10 emails per
  event type per hour with extras collapsed into one summary mail,
  `IBackgroundServiceTracker` run record, no exception ever reaches the caller).
- ✓ `IAdminEmailRecipientResolver` (Administrator role, `IsActive`, non-empty `Email` — no
  `EmailConfirmed` requirement — case-insensitive dedupe, plus `ExtraRecipients`); caches the
  last resolved list in a singleton and uses it when the DB read throws.
- ✓ `AdminEmailTemplateRenderer` (org-name header, detail table, `BaseUrl` action link, plain
  text footer, no logo; HTML-encoded values).
- ✓ Failure surfacing: `SystemAlert` in-app notification to admins on final failure (in-app
  only, wrapped in try/catch), `LastSendError` on the provider, `/admin/system` block
  (`AdminSystemController.GetSystemStatusAsync` + `SystemPage.razor`).
- ✓ **Unified SMTP source:** `SmtpEmailSender` / `AuthService` resolve SMTP from
  `AdminEmailSettingsProvider` when `AdminEmail:Host` is set, else fall back to the existing
  `Smtp` config section (`SmtpOptions`); `SmtpOptions.BaseUrl` stays the fallback for
  `AdminEmail:BaseUrl`. Fix the existing sender ignoring `SmtpOptions.UseStartTls` while here.
- ✓ Register everything in `Program.cs` (hosted service + tracker).

**Done when:** dispatcher + resolver + template tests pass with a fake transport.

### Phase D — Admin API + audit

- ✓ `GET` / `PUT` / `POST test` endpoints as above; validation mirrored in the service layer
  (never trust the client); password never returned or logged; audit on every change; test-send
  rate-limited.
- ✓ Test endpoint gates on `IsConfigured` (not `Enabled`), returns 400 when the calling admin
  has no email address, and works while the master switch is still off.

**Done when:** controller tests pass (auth policy, validation, no secret in response, audit row
written, test rate limit).

### Phase E — Admin UI

- ✓ `EmailNotifications.razor` + `EmailNotifications.razor.cs` (cards, validation, toasts,
  password handling, self-only test button, status pill showing configured / last error).
- ✓ Only wired group toggles are rendered (v1: `NotifyUsers`, `NotifySystem`).
- ✓ Hint text notes that the last test result / last send error clear when the server restarts.
- ✓ `AdminNavCatalog.Items` entry + `MaterialSvgIcons` path (if new icon) + nav catalog guard
  tests still pass.
- ✓ `./scripts/check-blazor-standards.sh` passes.

**Done when:** page loads `/admin/email-notifications`, saves, reloads, test mail arrives (live).

### Phase F — Event wiring (v1 set)

- ✓ `AdminEmailEventSubscriber` (`IHostedService`, same shape as `NotificationEventSubscriber`):
  subscribes `IEventHandler<UserCreatedEvent>` and `IEventHandler<UserDeletedEvent>`.
- ✓ Add `UserName` to `UserDeletedEvent` (set it in `UserManagementService`, where
  `userToDelete` is still in scope) so the deletion mail names the user.
- ✓ Skip `UserCreatedEvent.IsDemoUser` registrations.
- ✓ Backup success/failure: replace the TODO branch in `BackupHostedService` (keep the
  `Backup:NotifyOnSuccess` / `Backup:NotifyOnFailure` gates) with dispatcher calls — in the
  `result.Success == false` branch **and** in the `catch` block.
- ✓ Database outage / recovery: subscribe to `DatabaseConnectivityState.AvailabilityChanged`
  (transition-only; dedupe window prevents flap-spam; recipients come from the cached list while
  the DB is down).
- ✓ (Follow-up phases) one call/event per row in the remaining event catalogue tables — wired
  2027-01-01 (Security, Modules, Users, System rows; see Phase I).
- ✓ (Follow-up, if approved) add audit + hook for administrator role grant/revoke —
  `user-roles-changed` audit entry + `user.roles_changed` email in `UserManagementController`.

**Done when:** registering a user, a failing backup, and a DB outage each produce one email per
admin; disabling the master toggle silences everything.

### Phase G — Tests

- ✓ Unit: provider (incl. last-good snapshot when the DB read throws), cipher round-trip +
  fail-closed, resolver (inactive/no-email; unconfirmed included), template HTML-encoding,
  dedupe window + one-off bypass (fake `TimeProvider`), flood cap + summary mail, due-time
  retry does not block other events, dispatcher drop, failure → `SystemAlert` + `LastSendError`,
  `SmtpEmailSender` prefer-settings/fallback precedence, controller validation/authorization/
  audit.
- ✓ Fixed-row test: generic settings API `PUT`/`DELETE` on `AdminEmail:Password` returns 400
  `SETTING_FIXED` and the generic list does not expose the row.
- ✓ Validation test: `Security=None` + `Username` is rejected.
- ✓ Test endpoint: works with `Enabled=false`; 400 when the caller has no email.
- ✓ Backup exception path (`catch`) dispatches the failure mail.
- ✓ Integration: in-process test asserting an enqueued event produces exactly one transport call
  per admin and zero when disabled.
- ✓ Regression: existing `SmtpEmailSender` tests unaffected; `BackupHostedService` tests updated
  for the new dispatcher dependency.
- ✓ Optional: hostile-input test for header injection (`FromName`, `Host` containing CR/LF) and
  HTML injection (display name with `<script>`).

### Phase H — Docs, live verification

- ✓ `docs/admin/EMAIL_NOTIFICATIONS.md` (operator guide: enable, SMTP fields, test, event list).
- ✓ `docs/admin/server/CONFIGURATION.md` — note that admin email settings live in
  `SystemSettings`, not appsettings.
- ✓ Targeted edits to `docs/IMPLEMENTATION_CHECKLIST.md` and `docs/MASTER_PROJECT_PLAN.md`
  (`✓` / `☐` visual checkboxes only).
- ✓ Live verification (2027-01-01): real SMTP account configured through the UI — **Send test
  email** delivered; a user was deleted (`testdude2`) and the deleted-user mail arrived.
- ☐ Live verification — remaining: test mail while **Enabled** is still off; register a new user
  and confirm the admin receives the mail; break the SMTP config and confirm the retry → audit
  entry → bell `SystemAlert` → `/admin/system` block; toggle **Enabled** off and confirm the
  next registration sends nothing; restart the server and confirm the settings (and encrypted
  password) survive.

### Phase I — Relay quota & follow-up event groups (2027-01-01)

- ✓ **Daily relay limit** — configurable `AdminEmail:DailyRelayLimit` setting (default `500`,
  `0` = no limit) matching the SMTP provider's rule (per mailbox, rolling 24 hours, one relay
  per recipient, CC/BCC count, unused relays do not carry over). Editable on
  `/admin/email-notifications` with a live "relays used in the last 24 hours" readout.
- ✓ **Rolling counter** — `AdminEmailRelayCounter` (`IAdminEmailRelayCounter`): reserve → commit
  on accepted send / release on failure; timestamps persisted in the hidden `AdminEmail:RelayUsage`
  system setting (fixed + masked in the generic settings API) so a restart does not reset it.
- ✓ **Enforcement** — dispatcher defers unsent recipients until a relay frees up (not a failure,
  no alert); **Send test email** returns a rate-limit message; transactional mail through the
  same (admin-email) SMTP settings is skipped with a warning. Legacy `Smtp:` config mailbox is
  not counted.
- ✓ **Security group hooks** — MFA disabled / backup codes regenerated (`MfaController`),
  repeated failed sign-ins (`LoginFailureAlertTracker`: 5 in 15 min, bursty), OIDC key rotation
  manual (`AdminController`) + automatic (`OidcKeyRotationService`), policy setting changes
  (MFA-for-all, closed system, demo mode).
- ✓ **Modules group hooks** — install / upgrade / unverified install / verification failure /
  rollback (`ModulePackageInstaller`), uninstall (`AdminController`), process crash
  (`ProcessSupervisor`, bursty), store revocation warnings (`ModuleRevocationAlertTracker`,
  once per signature per 24 h, checked when the store page loads).
- ✓ **Users + System hooks** — user disabled / enabled / password reset / role change with a new
  `user-roles-changed` audit entry (`UserManagementController`), server restart requested
  (`AdminController`), module quota suspension (`ModuleUsageMonitor`).
- ✓ **UI** — `NotifySecurity` and `NotifyModules` toggles rendered; relay limit field + usage
  hint; `check-blazor-standards.sh` passes.
- ✓ **Tests** — `AdminEmailRelayCounterTests`, validator/provider relay-limit tests,
  test-sender + `SmtpEmailSender` quota tests, dispatcher deferral test, tracker tests,
  UserManagementController hook/audit tests, AdminController hook tests, module installer hook
  tests, ModuleUsageMonitor quota-email test.

## Security & privacy checklist

- **Password never leaves the server**: not in `GET` responses, not in logs, not in audit
  descriptions; the generic settings API cannot read or write the `AdminEmail:Password` row
  (fixed + masked). Use the existing `Collabora:TokenSigningKey` write-only pattern.
- **Logging**: no email addresses, no account ids, no message bodies in logs (per
  `.github/instructions/csharp-security-static-analysis.instructions.md`); wrap any
  user-derived string in `LogSanitizer.Sanitize` if it ever has to be logged.
- **Templates**: HTML-encode every dynamic value (usernames, display names, module names, paths).
- **Header injection**: build From/To/Subject via MailKit typed APIs; reject CR/LF in `Host`,
  `FromName`, `FromAddress`.
- **No cleartext credentials**: `AdminEmail:Security=None` is rejected when `Username` is set.
- **Authorization**: every endpoint `RequireAdmin`; test-send rate-limited; extra recipients are
  validated email addresses.
- **Audit**: every settings change + every final send failure; never the value of the password.
- **Encryption at rest**: DataProtection (`IModuleSettingCipher`, purpose-scoped to
  `dotnetcloud.core`); the key ring must persist across restarts — confirm the deployed key-ring
  path in live verification.

## Decisions log

Each question was presented one at a time with clickable options; answers recorded 2027-01-01.

| #   | Question                 | Decision                                                                                                                                                              |
| --- | ------------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1   | v1 event scope           | Proposed v1 set: **new user registered** (+ user deleted), **backup failure/success**, **DB outage/recovery**; rest of the catalogue as follow-up hooks.              |
| 2   | Recipients               | Every active `Administrator` role user with a non-empty `Email` (no `EmailConfirmed` requirement) **plus** an optional `ExtraRecipients` field (e.g. shared mailbox). |
| 3   | Toggle granularity       | Master `Enabled` + **four group toggles** (Security / Users / Modules / System); v1 renders only the wired ones (Users, System).                                      |
| 4   | Test email target        | Send test **to the logged-in admin only**; server-side rate limit 1/min.                                                                                              |
| 5   | Existing `Smtp:` section | **Unify:** admin settings become the source for `SmtpEmailSender` (confirm-email / password reset) too; fall back to the config-file `Smtp` section when unset.       |
| 6   | Secret storage           | Encrypt the `AdminEmail:Password` `SystemSetting` row with `IModuleSettingCipher`; API exposes `HasPassword` only.                                                    |
| 7   | From / Reply-To          | `FromAddress` explicitly required; `Reply-To` = `FromAddress`.                                                                                                        |
| 8   | Failure visibility       | **All of the above:** log + audit entry + admin page status pill + in-app `SystemAlert` to admins + `/admin/system` block.                                            |
| 9   | Mail branding            | Organisation name in the header (from configured `organizationName`), plain layout, no logo.                                                                          |
| 10  | Dedupe                   | Fixed **15-minute** per-event-type window for bursty events; one-off events (new user, user deleted, backup result) bypass dedupe; no control on the page.            |
| 11  | Branch                   | `feat/email-admin-new-user` implements **Phase A–F** of this plan.                                                                                                    |

## Review fixes applied (ponytail review, 2027-01-01)

- ✓ `AdminEmail:Password` row is fixed + masked in the generic settings API.
- ✓ Database-outage mail uses a cached recipient list and last-good settings snapshot;
  failure side-effects (`SystemAlert`, audit) are try/catch.
- ✓ Flood cap: 10 emails per event type per hour + summary mail; demo registrations skipped.
- ✓ Test email gated on `IsConfigured`, not `Enabled`; 400 when the caller has no email.
- ✓ `Security=None` with a username/password rejected.
- ✓ `AdminEmail:RateLimitMinutes` key removed — 15 min is a code constant.
- ✓ Only wired toggles (`NotifyUsers`, `NotifySystem`) rendered in v1.
- ✓ `UserDeletedEvent` gains `UserName` so the deletion mail names the user.
- ✓ Backup `catch` branch also dispatches the failure mail.
- ✓ Tests added for the four new rules (fixed row, None+password, test gate, backup catch).
- ✓ Retries are due-time scheduled (worker not blocked); 10 s SMTP connect timeout.
- ✓ Dropped-message audit limited to one per 15-minute window.
- ✓ Page hint notes that `LastTest` / `LastSendError` clear on server restart.

## Review fixes applied (ponytail review round 2, 2027-01-01)

- ✓ `AdminEmailRelayCounter`: a failed load of the persisted window is retried after one minute
  and merged with the in-memory relays; the row is never rewritten before it has been read, so a
  failed load can no longer erase the stored 24-hour count
  (`FailedLoad_IsRetriedAndMerged_AndNeverOverwritesTheStoredWindow`).
- ✓ `AdminEmailSettingsProvider`: settings read back from the database are re-validated (the
  generic settings API can store raw `AdminEmail:*` rows) — `Security=None` with a username fails
  closed to `StartTls`, an invalid `FromAddress` marks SMTP unconfigured, invalid extra
  recipients are dropped.
- ✓ Legacy `Smtp:` transport mapping: port 465 → `SslOnConnect`; otherwise `StartTls` when
  `UseStartTls` (default) and `Auto` when off — no plaintext downgrade and port-465 installs keep
  working.
- ✓ `ClearPassword` together with a newly typed password now stores the new password.
- ✓ `ModuleRevocationAlertTracker` prunes signatures past the 24-hour repeat window.
- ✓ The dispatcher cancels its wait timer when a new event arrives (no lingering timer for a
  deferred delivery).
- ✓ `IAdminEmailRelayReservation.ReleaseAsync` replaces the blocking `Release()` (no synchronous
  semaphore wait on the gate held across database calls).

## Review fixes applied (ponytail review round 3, 2027-01-01)

- ✓ `SmtpEmailSender` takes over transactional mail only when the stored `AdminEmail:*` settings
  are complete (`IsConfigured`) — a half-saved host (no From address, or a username without a
  stored password) no longer breaks confirm-email / password-reset; the `Smtp` section keeps
  working until the setup is finished.
- ✓ One shared SMTP send path (`SmtpAdminEmailTransport.SendMessageAsync`) used by both
  administrator and transactional mail — one hard 10 s connection budget instead of MailKit's
  per-operation default; the duplicated MailKit send code is gone.
- ✓ The SMTP QUIT (disconnect) is best-effort and outside the 10 s failure budget: a slow QUIT
  after `SendAsync` returned no longer fails a delivered mail (which the dispatcher would retry
  and send duplicates for).
- ✓ The dispatcher re-checks the event-group toggle when a queued/retried/deferred delivery is
  actually sent, so turning a group off stops mail that is already waiting.
- ✓ `AdminEmailTestSender` releases its relay reservation when the send is cancelled
  (browser abort) instead of leaking a relay for 24 hours.
- ✓ `AuthService` creator attribution has tests (closed-system admin → `CreatedByUserId` /
  `CreatedByUserName` set; self-registration → both null).
- ✓ Two identical "untrusted module package refused" event blocks merged into one helper.

## References

- `src/Core/DotNetCloud.Core/Constants/SystemSettingKeys.cs` — key + default convention
- `src/Core/DotNetCloud.Core.Auth/Services/SmtpEmailSender.cs`, `Configuration/SmtpOptions.cs`
- `src/Core/DotNetCloud.Core/Modules/IModuleSettingCipher.cs`, `Core.Server/Sandbox/ModuleSettingCipher.cs`
- `src/Core/DotNetCloud.Core.Server/Controllers/AdminController.cs` — settings REST + audit pattern
- `src/UI/DotNetCloud.UI.Web.Client/Pages/Admin/ChatSettings.razor(.cs)` — card-page template
- `src/UI/DotNetCloud.UI.Web/Services/AdminNavCatalog.cs`, `MaterialSvgIcons.cs`
- `src/Core/DotNetCloud.Core.Server/Services/NotificationEventSubscriber.cs`, `NotificationProducer.cs`,
  `NullEmailChannel.cs`, `NotificationFanOutDispatcher.cs`
- `src/Core/DotNetCloud.Core.Server/Services/BackupHostedService.cs` (TODO at success/failure branches)
- `src/Core/DotNetCloud.Core.Server/Services/DatabaseConnectivityState.cs` (`AvailabilityChanged`)
- `src/Core/DotNetCloud.Core.Server/Controllers/AdminSystemController.cs`, `src/UI/DotNetCloud.UI.Web.Client/Pages/Admin/SystemPage.razor(.cs)` — `/admin/system` status block
- `docs/ADMIN_BROADCAST_PLAN.md`, `docs/CHAT_ADMIN_SETTINGS_PLAN.md` — plan document format
