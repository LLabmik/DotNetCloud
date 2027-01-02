# Administrator Email Notifications

> **Last Updated:** 2027-01-01
> **Audience:** System administrators

---

## Overview

DotNetCloud can email **administrator accounts** when notable events happen on the server — a new
user registers, a user is deleted, a scheduled backup fails or succeeds, the database goes down
and comes back.

Everything is configured in the admin UI at **`/admin/email-notifications`**. No `appsettings.json`
change is needed: the SMTP settings are stored in the database (`SystemSettings`, module
`dotnetcloud.core`) and are the source of truth once saved.

The feature is **off by default** — most self-hosted installs have no mail account to send from.
While the master switch is off, every event is a silent no-op.

> **Not the same as the Email module.** This feature emails *administrators* about the
> platform. Per-user mailboxes (IMAP/SMTP) belong to the Email module, and bell/push notification
> emails to regular users are a separate channel. Neither is affected by these settings.

---

## Enable and configure

1. Open **Admin → Email Notifications** (`/admin/email-notifications`).
2. Fill in the **Enable & SMTP Server** card:

   | Field             | Notes                                                                                                                      |
   | ----------------- | -------------------------------------------------------------------------------------------------------------------------- |
   | **SMTP host**     | Hostname only — e.g. `smtp.example.com`. No scheme (`smtp://`), no whitespace.                                            |
   | **SMTP port**     | `1`–`65535`. Usually `587` (STARTTLS) or `465` (implicit TLS).                                                             |
   | **Security**      | `StartTls` (default), `SslOnConnect`, or `None`. **`None` is rejected when a username is set** — no plaintext credentials. |
   | **SMTP username** | Leave blank for an unauthenticated relay.                                                                                  |
   | **SMTP password** | Stored encrypted; write-only. Leave blank on save to keep the stored password. Tick **Clear stored password** to remove it. |
   | **From address**  | Required when enabled; also used as `Reply-To`.                                                                            |
   | **From name**     | Display name next to the From address.                                                                                     |
   | **Base URL**      | Public URL of this server (e.g. `https://cloud.example.com`) for the "Open in DotNetCloud" link. Blank = links omitted.   |
   | **Daily relay limit** | Your SMTP provider's daily relay limit for the **rolling 24-hour** window. Default `500`; `0` = no limit. One recipient = one relay. |

3. Pick what to notify in the **What to Notify** card (see [Event list](#event-list)).
4. Optionally add shared mailboxes in **Extra recipients** (comma-separated).
5. Click **Save Settings**.
6. Click **Send Test Email**. This sends a message **to your own admin account only** and works
   even while the master switch is off — as long as SMTP is configured (`Host` and `From address`
   set, and either no username or a stored password). The button is rate-limited to one attempt
   per minute per administrator.
7. Tick **Send administrator emails** (the master switch) and click **Save Settings** again.

### The status pill

The card shows **Configured / Not configured** (SMTP readiness) and **Enabled / Disabled** (the
master switch) as separate badges, plus:

- **Last test** — result of the most recent *Send Test Email*.
- **Last send error** — the last delivery that failed after all retries.
- **Relays used in the last 24 hours** — the rolling count against the daily relay limit (and the
  time the next relay frees up when the limit is reached).

These values are kept **in memory only** and clear when the server restarts (the relay count is
persisted, so it survives a restart).

---

## Daily relay limit (provider quota)

Many SMTP providers cap how many messages a mailbox can relay per day. DotNetCloud enforces that
cap as a **rolling 24-hour window**:

- Every recipient is **one relay**. The dispatcher sends one message per recipient (no shared
  To/Bcc), so the provider's "CC and BCC count toward the limit" rule never undercounts.
- The limit is the **`Daily relay limit`** setting (`AdminEmail:DailyRelayLimit`, default `500`,
  `0` = no limit) — change it to match your provider on `/admin/email-notifications`.
- **Rolling 24 hours, not a calendar day** — a relay frees up exactly 24 hours after it was used;
  unused relays do **not** carry over (as the provider counts them).
- A relay is counted only when the SMTP server accepts the message: a failed send releases its
  slot.
- **When the limit is reached:**
  - administrator notification emails are **deferred** (not dropped) and delivered as soon as a
    relay frees up — waiting for a relay is not a delivery failure and does not raise an alert;
  - **Send test email** returns a message with the time the next relay is available;
  - transactional email routed through these SMTP settings (confirm email, password reset) is
    skipped with a warning instead of exceeding the quota.
- The usage timestamps are persisted in the hidden `AdminEmail:RelayUsage` system setting, so a
  server restart does not reset the count.
- The counter is shared between administrator notifications, test emails and transactional mail
  **only when the SMTP server comes from these settings** — the legacy `Smtp:` configuration
  section has its own mailbox and its own provider quota.

---

## Who receives the emails

Every active user in the **Administrator** role with a non-empty email address — `EmailConfirmed`
is **not** required (self-hosted installs often never verify mailbox ownership) — plus any
addresses in **Extra recipients**, de-duplicated case-insensitively.

- One message is sent **per recipient**; administrator addresses are never disclosed to each
  other (no shared To/Bcc list).
- The last successfully resolved recipient list is kept in memory and reused when the database
  cannot be read, so the "database unavailable" mail still has recipients while the DB is down.

---

## Event list

The group toggles gate whole event families.

### User events (`AdminEmail:NotifyUsers`)

| Event                          | Notes                                                              |
| ------------------------------ | ------------------------------------------------------------------ |
| New user registered            | Demo-user registrations are skipped.                               |
| User deleted                   | Includes the deleted user's name.                                  |
| User disabled / enabled        | An administrator disabled or re-enabled the account.               |
| Admin password reset           | An administrator reset the user's password.                        |
| Administrator role changed     | Granted or revoked — also written to the audit trail.              |

### Security events (`AdminEmail:NotifySecurity`)

| Event                                        | Notes                                                       |
| -------------------------------------------- | ----------------------------------------------------------- |
| MFA disabled                                 | A user turned off TOTP two-factor authentication.           |
| MFA backup codes regenerated                 | New recovery codes were generated for an account.           |
| Repeated failed sign-ins                     | 5 failures in 15 minutes (bursty — deduplicated).           |
| OpenIddict keys rotated                      | Manual rotation and the automatic 90-day rotation.          |
| Security policy changed                      | MFA-for-all-users, closed-system mode or demo mode toggled. |

### Module events (`AdminEmail:NotifyModules`)

| Event                                        | Notes                                                             |
| -------------------------------------------- | ----------------------------------------------------------------- |
| Module installed / upgraded                  | Includes module, version, previous version and signing key.       |
| Module package rejected / unverified install | Failed verification, refused untrusted package, or unverified install. |
| Module uninstalled / rolled back             | Includes whether the data store was destroyed.                    |
| Module process crashed                       | Bursty — a crash loop produces one mail per 15-minute window.     |
| Store revocation warning                     | Withdrawn/unlisted installed versions (once per signature per day; checked when the store page loads). |

### System events (`AdminEmail:NotifySystem`)

| Event                        | Notes                                                                                   |
| ---------------------------- | --------------------------------------------------------------------------------------- |
| Scheduled backup succeeded   | Also honours the `Backup:NotifyOnSuccess` setting.                                      |
| Scheduled backup failed      | Covers both a reported failure and a backup job that threw. Honours `Backup:NotifyOnFailure`. |
| Database unavailable         | Bursty event — see the dedupe window below.                                            |
| Database connection restored | Bursty event — see the dedupe window below.                                            |
| Server restart requested     | An administrator requested a graceful restart.                                          |
| Module suspended for quota   | The module exceeded its measured resource quota and was stopped.                        |

### Dedupe window and flood cap

- **Bursty events** (database outage/recovery) are deduplicated per event type with a fixed
  **15-minute** window. (Code constant — not a setting.)
- **One-off events** bypass the dedupe window but are capped at **10 emails per event type per
  hour**. Further occurrences inside the hour collapse into one summary email ("N more
  occurrences of …").

---

## Delivery, retries and failure handling

- Sends happen on a bounded in-memory queue; the queue holds up to 500 events. If it is full,
  the newest event is dropped with a warning (and at most one audit entry per 15 minutes).
- A failed send is retried **3 times** at 5 s / 30 s / 2 min. Retries are scheduled by due time,
  so other queued events keep moving. The SMTP connect timeout is 10 s.
- After the last attempt the failure is:
  - logged at `Error` (event key and exception type only — never addresses or bodies);
  - written to the audit log (`admin-email-failed:<eventKey>:<ExceptionType>`);
  - surfaced as an in-app **SystemAlert** notification to the administrators (in-app only — a
    failing mail path can never trigger more email);
  - shown as the **Last send error** on `/admin/email-notifications` and in the
    **Admin Email** block on `/admin/system`.

---

## Storage, secrecy and security

All keys live in the `dotnetcloud.core` module of `SystemSettings` (`AdminEmail:*`):

`AdminEmail:Enabled`, `AdminEmail:Host`, `AdminEmail:Port`, `AdminEmail:Security`,
`AdminEmail:Username`, `AdminEmail:Password`, `AdminEmail:FromAddress`, `AdminEmail:FromName`,
`AdminEmail:BaseUrl`, `AdminEmail:NotifySecurity`, `AdminEmail:NotifyUsers`,
`AdminEmail:NotifyModules`, `AdminEmail:NotifySystem`, `AdminEmail:ExtraRecipients`,
`AdminEmail:DailyRelayLimit`, and the internal `AdminEmail:RelayUsage` counter row.

- **`AdminEmail:Password` is encrypted at rest** with the server's DataProtection ring. It is
  write-only: `GET /api/v1/core/admin/email-notifications` returns only `HasPassword`, and the
  value is never logged or returned in an audit description.
- The password row is **fixed**: the generic settings API rejects `PUT`/`DELETE` on it
  (`400 SETTING_FIXED`), and the generic `GET /api/v1/core/admin/settings` list omits it so the
  ciphertext never reaches the browser. Only the dedicated endpoint writes it. The same guard
  hides the internal `AdminEmail:RelayUsage` counter row.
- If the cipher is unavailable or decryption fails, the password is treated as unset (fail-closed,
  warning logged; no plaintext fallback).
- Every settings change is audited (`EntityType = AdminEmailSettings`, description
  `admin-email-setting:<key>` — key only, never the value).
- `Security = None` cannot be combined with a username, so SMTP credentials are never sent in
  plaintext.
- The **test email** button requires SMTP to be configured but not the master switch, and sends
  only to the calling administrator's own address.

---

## API reference

All endpoints require the `RequireAdmin` policy.

| Method | Route                                              | Purpose                                                              |
| ------ | -------------------------------------------------- | -------------------------------------------------------------------- |
| `GET`  | `/api/v1/core/admin/email-notifications`           | Effective settings (no password) + `HasPassword`, `IsConfigured`, `LastTest`, `LastSendError`. |
| `PUT`  | `/api/v1/core/admin/email-notifications`           | Validate + save all `AdminEmail:*` settings; blank password keeps the stored one; `clearPassword` clears it. |
| `POST` | `/api/v1/core/admin/email-notifications/test`      | Send a test email to the calling admin only. `400` when the caller has no email address; `429` when the 1/min rate limit is hit. |

Errors use the standard envelope: `{ "success": false, "error": { "code", "message" } }`.

---

## Legacy `Smtp` configuration section

The `Smtp` section in `appsettings.json` (used by transactional auth mail — confirm-email,
password reset) is still read as a **fallback** when the stored `AdminEmail:*` settings are not
complete. Once an administrator saves a usable SMTP configuration in `/admin/email-notifications`
(a host, a valid From address, and a password whenever a username is set), the stored settings
take precedence for both administrator notifications and transactional email. A half-saved host
(no From address, or a username without a stored password) does **not** take over transactional
mail — the legacy section keeps working until the setup is finished. `Smtp:BaseUrl` remains the
fallback when `AdminEmail:BaseUrl` is blank.

Transport security for the legacy section: port `465` always uses implicit TLS (SMTPS); any other
port uses STARTTLS when `Smtp:UseStartTls` is `true` (the default) and opportunistic TLS (`Auto`)
when it is `false` — credentials are never downgraded to plaintext.

See [Server Configuration Reference](server/CONFIGURATION.md#system-settings-admin-dashboard) for
the note on where these settings live.

---

## Troubleshooting

| Symptom                                        | Check                                                                                                                         |
| ---------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------- |
| Test button disabled                           | Fill in **SMTP host** and **From address** (and password if a username is set), save, then test.                              |
| `429` from the test endpoint                   | Wait one minute — test sends are limited to one per minute per administrator.                                                |
| "Last send error" on the page                  | The event key and exception type are shown; look up the matching `Error` log line (no addresses/bodies are logged).          |
| No mail for a new user                         | Master switch on, **User events** on, SMTP configured, and the registration was not a demo account.                          |
| No mail for a failing backup when backups fail | The backup's own `Backup:NotifyOnFailure` setting (default `true`) gates the mail as well.                                   |
| No mail while the database is down             | Recipients come from the last known list; if the server has resolved recipients since it started, that list is used.          |
| Configuration lost after restart               | Settings are stored in the database and should survive; the **Last test** and **Last send error** badges always reset.       |
