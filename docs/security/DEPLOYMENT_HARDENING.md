# Deployment Hardening Guide

**Last Updated:** May 14, 2026

---

## Overview

This guide provides security hardening recommendations for self-hosted DotNetCloud deployments. Follow these guidelines to ensure your instance is configured securely.

---

## Prerequisites

- Linux server (Debian 12+ or Ubuntu 22.04+ recommended)
- Reverse proxy (nginx — auto-configured; or bring your own)
- PostgreSQL 16+
- Valid TLS certificate (Let's Encrypt recommended)

---

## 1. TLS Configuration

### Certificate Validation

- **Never disable TLS validation in production.** The `AllowInsecureTls` option exists for development environments with self-signed certificates only.
- Ensure your TLS certificate is from a trusted CA (Let's Encrypt, ZeroSSL, etc.)
- HSTS is enabled by default with a 1-year max-age — this is appropriate for production.

### Configuration

```json
{
  "Kestrel": {
    "EnableHttps": true,
    "HttpsPort": 5443,
    "CertificatePath": "/path/to/your/certificate.pfx"
  }
}
```

**Do not** set `Files:Collabora:AllowInsecureTls` to `true` in production unless you fully understand the MITM risk.

---

## 2. Database Security

### Connection Strings

Production database credentials must be provided via the `DOTNETCLOUD_DB_CONNECTION` environment variable:

```bash
export DOTNETCLOUD_DB_CONNECTION="Host=db.example.com;Database=dotnetcloud;Username=dotnetcloud;Password=your-strong-password"
```

**Never** store production credentials in `appsettings.json` or any file in the repository.

### PostgreSQL Hardening

- Use a dedicated database user (not `postgres` superuser)
- Restrict network access — bind PostgreSQL to localhost or private network
- Enable TLS for database connections
- Set strong password (30+ characters, mixed case, special chars)
- Regularly backup and test restoration

---

## 3. Rate Limiting

Default limits are intentionally permissive for self-hosted deployments. For high-security environments, reduce these limits:

```json
{
  "RateLimiting": {
    "Enabled": true,
    "GlobalPermitLimit": 100,
    "GlobalWindowSeconds": 60,
    "AuthenticatedPermitLimit": 500,
    "AuthenticatedWindowSeconds": 60
  }
}
```

Recommended minimums for shared hosting:

- Authenticated: 500 requests per 60 seconds
- Unauthenticated: 100 requests per 60 seconds
- Auth endpoints (login, register): 10 requests per 60 seconds per IP

---

## 4. Host Header Validation

`AllowedHosts` is deployment-specific. The shipped default is not a security boundary by itself;
set it to the exact hostnames your instance serves:

```json
{
  "AllowedHosts": "localhost;cloud.example.com"
}
```

Update this to match your actual domain(s):

```json
{
  "AllowedHosts": "cloud.example.com;*.example.com"
}
```

---

## 5. CORS Configuration

CORS is configured with explicit origins only — `AllowAnyOrigin` is never used.

For production, set your actual domains:

```json
{
  "Cors": {
    "AllowedOrigins": ["https://cloud.example.com"],
    "AllowCredentials": true
  }
}
```

---

## 6. File Upload Security

### Current Status

File uploads are validated by `FileValidationService` (`src/Core/DotNetCloud.Core/Security`): it
enforces an extension whitelist, MIME type and magic-byte checks, and size limits. It is wired into
the core server and the module hosts.

For defense in depth you can still:

1. Configure the reverse proxy to block dangerous file types at the ingress level
2. Monitor upload directories for suspicious files
3. Add ClamAV integration for malware scanning if your threat model requires it

### nginx Configuration (Built-in Templates)

The auto-generated nginx configuration includes:

- `X-Content-Type-Options: nosniff` (except video streaming endpoints)
- Request body size limits (matching Kestrel MaxRequestBodySize)
- Proper CSP headers

---

## 7. Logging & Monitoring

### Sensitive Data

The `RequestResponseLoggingMiddleware` automatically masks:

- `access_token`, `token`, `api_key`, `apikey`, `secret`, `password`

### Recommended Production Log Level

```json
{
  "Serilog": {
    "ConsoleMinimumLevel": "Warning",
    "FileMinimumLevel": "Information"
  }
}
```

### Monitoring

- Enable OpenTelemetry metrics and tracing for production monitoring
- Configure health check endpoints: `/health`, `/health/ready`, `/health/live`
- Set up Prometheus + Grafana dashboards for long-term observability

---

## 8. Secret Management

### What NOT to Do

- ❌ Store secrets in `appsettings.json`
- ❌ Store secrets in source control
- ❌ Use default/dev passwords in production

### What to Do

- ✅ Use `DOTNETCLOUD_DB_CONNECTION` environment variable for database credentials
- ✅ Use `.NET User Secrets` for local development (`dotnet user-secrets set`)
- ✅ Use a secrets manager (Hashicorp Vault, Azure Key Vault, etc.) for production
- ✅ Rotate secrets periodically

---

## 9. Module Isolation

Each module runs as a separate OS process, supervised by the core. In production:

- **Modules run under the core's service account** (per-module OS accounts are a public-store launch
  gate, not implemented). The boundary between modules is the API: per-launch credential, capability
  grants and per-user consent — *not* the OS user.
- Each module gets its own directory, `<DOTNETCLOUD_DATA_DIR>/modules/<id>/{config,data,run}`, at `0700`,
  and never receives the core's `config.json` or DataProtection key ring.
- The core↔module transport is a per-module Unix socket (directory `0700`, socket `0600`) on Linux and
  a `CurrentUserOnly` Named Pipe on Windows. Loopback TCP is the fallback (`Modules__Transport=Tcp`)
  and should only be used where a shared filesystem is impossible.
- A module with `dataStore: "isolated"` gets its own database schema and login principal; that
  principal is denied `core`, every sibling schema and database-scoped DDL.
- Sandboxing is on by default. The transitional `ProcessSupervisor:AllowLegacyAccess` override
  (bundled modules only, never store-tier) ships **true** so v1 manifests keep working; set it to
  `false` once every bundled module is on manifest v2. While on, it hands those modules the shared
  config/data directories.
- No module accesses another module's database, files or endpoint.

In containers, mount the data directory into every module container so the socket path is visible to
both ends, or set `Modules__Transport=Tcp`; see `docs/modules/MODULE_SECURITY.md` §9.4. The
auto-generated systemd unit handles the directory layout and `ProtectSystem` hardening.

---

## 10. Content Security Policy (CSP)

### Current Policy

The CSP header is centralized in `CspPolicy` (`src/Core/DotNetCloud.Core.ServiceDefaults/Middleware/CspPolicy.cs`)
and applied by `SecurityHeadersMiddleware`. The policy is strict — no `unsafe-inline` and no `unsafe-eval`:

```
default-src 'self'; script-src 'self' 'wasm-unsafe-eval' 'sha256-Ytp6HHJSMdL/d3ApRhLUpLA1qcBUJs/I50faPdWhUZw=' 'sha256-RnuCcxxWUg+bO/ctB+WDXamgM0HHQPXLhk5J0IDXT54=' 'sha256-JqHvlAUKT6P5m4HK/7n20uRVrQkhMsVXaQ888/G9Qwo='; style-src 'self' 'unsafe-inline'; img-src 'self' data: https:; font-src 'self' data:; connect-src 'self' ws: wss:; media-src 'self' blob:; worker-src 'self' blob:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'; upgrade-insecure-requests;
```

When Collabora is configured, `CspPolicy.WithCollabora(origin)` additionally emits `frame-src`/`child-src` for
the Collabora origin so its UI can be embedded in an iframe.

> **Keeping the hashes valid.** The value actually served comes from
> `Security:SecurityHeaders:ContentSecurityPolicy` in `src/Core/DotNetCloud.Core.Server/appsettings.json`,
> which overrides the `CspPolicy.Default` fallback — so the hash list must be kept in sync in **both** files.
> Each hash covers the **exact rendered text** between `<script>` and `</script>`: re-indenting or reflowing
> an inline script changes its hash, and the browser then blocks it. This silently broke the
> `window.blazorCulture` bootstrap on 2026-09-27, which stalled every `InteractiveAuto` page (the WASM
> client calls `blazorCulture.get` at startup and `MainLayout` hosts the `CultureSelector`).
> `CspInlineScriptTests` (`tests/DotNetCloud.Core.Server.Tests/Middleware`) recomputes the hashes from the
> razor sources and fails the build on any drift.

### Why `wasm-unsafe-eval` but not `unsafe-eval` / `unsafe-inline`

On .NET 8+ the client-side Blazor Mono runtime is compiled to native WebAssembly, so only
`wasm-unsafe-eval` is required for WebAssembly compilation — `unsafe-eval` (JavaScript `eval`) is **not** needed.
`unsafe-inline` is also unnecessary because the app's few static inline `<script>` blocks are allow-listed by
SHA-256 hash:

| Inline script                                             | Purpose                                        |
| --------------------------------------------------------- | ---------------------------------------------- |
| `window.blazorCulture` (`App.razor`)                      | Culture bootstrap read by `blazor.web.js`      |
| Register timezone/locale autofill (`Register.razor`)      | Pre-fills timezone/locale on the register form |
| Change-password success redirect (`ChangePassword.razor`) | Redirects after a successful password change   |

Inline event handlers that previously embedded dynamic content were converted to Blazor `@onclick` handlers
backed by JS interop (MFA shared-key copy, register timezone "Detect" button), so the `unsafe-hashes` keyword
is not required either.

### Risk Mitigation

Beyond the strict CSP, XSS risk is further reduced by:

1. **Blazor's built-in antiforgery** — all interactive components go through the Blazor circuit with automatic antiforgery token validation
2. **API authentication** — all API endpoints require OAuth2 bearer tokens
3. **HtmlSanitizer** — all user-supplied HTML is sanitized before rendering (configurable via `DotNetCloud:HtmlSanitizer`)

### Cookie Security

All cookies are `Secure` + `HttpOnly`:

- **Identity app cookie** (`.AspNetCore.Identity.Application`) — `CookieSecurePolicy.Always` (`AuthServiceExtensions.cs`)
- **Localization cookie** (`.AspNetCore.Culture`) — `Secure = true` (`App.razor`, `CultureController`)
- **Antiforgery cookie** (`.AspNetCore.Antiforgery.*`) — `CookieSecurePolicy.Always` configured via `AddAntiforgery` in `Core.Server/Program.cs`

The two `Always` policies can be relaxed to `SameAsRequest` with `Security:AllowInsecureCookies=true`. That
switch exists only so a local instance served over plain `http://` can sign in: it defaults to `false`, is set
in `appsettings.Development.json` only, and **must never be enabled in production**. See
[CONFIGURATION.md → Security Cookies (Development Only)](../admin/server/CONFIGURATION.md#security-cookies-development-only).

### If an Inline Script Hash Drifts

If any allow-listed inline script's content changes (even whitespace/indentation), recompute its SHA-256 hash
(base64, over the raw text between `<script>` and `</script>`) and update it in **both** `CspPolicy.cs` and
`appsettings.json` (`Security:SecurityHeaders:ContentSecurityPolicy`). The browser dev-tools console prints the
required hash for any inline script blocked by the policy.

## 11. OIDC Key Rotation

DotNetCloud automatically rotates OpenIddict signing and encryption keys.

### How It Works

1. **Key storage:** RSA-2048 keys are stored as PEM files in `{DOTNETCLOUD_DATA_DIR}/oidc-keys/`
2. **Versioned filenames:** After rotation, keys use date-stamped filenames (e.g., `signing-key-2026-05-14.pem`)
3. **Multiple keys:** On startup, the server loads ALL keys from the directory — the most recent key signs new tokens, older keys are accepted for verification during the grace period
4. **Background service:** `OidcKeyRotationService` runs daily and checks if the newest key is older than the rotation interval

### Default Schedule

| Setting           | Default  | Description                                                 |
| ----------------- | -------- | ----------------------------------------------------------- |
| Rotation interval | 90 days  | How often a new key is generated                            |
| Key retention     | 120 days | How long old keys are kept (must exceed max token lifetime) |
| Check interval    | 24 hours | How often the background service checks                     |

### Configuration

Override defaults in `appsettings.json`:

```json
{
  "Auth": {
    "KeyRotation": {
      "RotationInterval": "90.00:00:00",
      "KeyRetentionPeriod": "120.00:00:00",
      "CheckInterval": "1.00:00:00"
    }
  }
}
```

### Manual Rotation

Two supported ways to force immediate rotation (both back up `oidc-keys/`, generate
fresh signing + encryption keys, and audit the action):

**1. Admin UI (recommended).** In the admin console, open **System Settings**
(`/admin/settings`) and click **Rotate OIDC Keys**. The server backs up the existing
keys, generates fresh RSA keys, sets the `core.OidcKeysPendingRestart` flag, and
records the rotation in the audit trail (`oidc-key-rotation`).

After rotation the page shows a **"restart to activate keys" banner**. Two choices:

- **Activate now** — calls `POST /api/v1/core/admin/restart`, which returns 202 and
  triggers a graceful stop after ~3 seconds. systemd (`Restart=always`) brings the
  service back up and the banner clears on startup.
- **Dismiss** — hides the banner for the session; it returns on the next page load
  until the server is restarted.

> **Existing installs:** the "Activate now" button requires the systemd unit to use
> `Restart=always` (new installs get this automatically). If your unit still says
> `Restart=on-failure`, a graceful stop would leave the service **down** — either
> update the unit (`sudo systemctl edit --full dotnetcloud` → `Restart=always` →
> `daemon-reload`) or restart manually with the script.

**2. Script.** From the repo root:

```bash
bash scripts/rotate-oidc-keys.sh
```

The script backs up `oidc-keys/` to `oidc-keys-backup-<timestamp>/`, generates a
fresh `signing-key-<date>.pem`, verifies it with `openssl rsa -check`, and prints
the restart command. **Record the backup path + date in the audit evidence**
(the auditor asks for rotation history). Restart the service for the new key to
take effect:

```bash
sudo systemctl restart dotnetcloud
```

The rotation API (`POST /api/v1/core/admin/security/rotate-oidc-keys`) backs up the
entire `oidc-keys/` directory, generates **both** signing and encryption keys, and
cleans up keys past the retention window — the same operations the automatic
90-day rotation performs.

Manual fallback (without the script or UI):

1. Delete the oldest key files from `oidc-keys/`
2. Restart the server — it will generate new keys automatically

### Emergency Key Revocation

In case of a suspected key compromise:

1. Delete or move the entire `oidc-keys/` directory
2. Restart the server — new keys will be generated
3. **All existing sessions will be invalidated** — users must re-login

---

## 12. Quick Checklist

### If You Suspect a Breach

1. **Isolate:** Take the server offline if possible
2. **Rotate secrets:** Change all database passwords, API keys, and OAuth client secrets
3. **Revoke tokens:** Clear the `oidc-keys/` directory and restart the server to force new signing keys
4. **Audit logs:** Review logs for unauthorized access patterns
5. **Update:** Apply the latest security patches

### Reporting a Vulnerability

See [VULNERABILITY_DISCLOSURE.md](./VULNERABILITY_DISCLOSURE.md).

---

## Quick Checklist

- [ ] TLS certificate from trusted CA installed
- [ ] `AllowInsecureTls` not set or set to `false`
- [ ] Database credentials from environment variable, not config file
- [ ] `AllowedHosts` configured with actual domain(s)
- [ ] CORS origins configured with actual domain(s)
- [ ] Rate limits reviewed and adjusted
- [ ] Logging level set to Warning for console
- [ ] File upload monitoring in place
- [ ] Regular backup schedule configured
- [ ] Security patches applied promptly
