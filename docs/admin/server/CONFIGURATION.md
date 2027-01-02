# DotNetCloud Server — Configuration Reference

> **Last Updated:** 2026-05-07  
> **Applies To:** DotNetCloud 0.7.x  
> **Audience:** System administrators

---

## Table of Contents

1. [Configuration Sources](#configuration-sources)
2. [Connection Strings](#connection-strings)
3. [Kestrel (Web Server)](#kestrel-web-server)
4. [Authentication](#authentication)
5. [CORS](#cors)
6. [Rate Limiting](#rate-limiting)
7. [SignalR (Real-Time)](#signalr-real-time)
8. [Logging (Serilog)](#logging-serilog)
9. [Telemetry (OpenTelemetry)](#telemetry-opentelemetry)
10. [API Versioning](#api-versioning)
11. [Security Headers](#security-headers)
12. [Security Cookies (Development Only)](#security-cookies-development-only)
13. [System Settings (Admin Dashboard)](#system-settings-admin-dashboard)
14. [Files Module](#files-module)
15. [Chat Module](#chat-module)
16. [Video Module](#video-module)
17. [Environment Variable Reference](#environment-variable-reference)

---

## Configuration Sources

DotNetCloud loads configuration in this order (later sources override earlier ones):

1. `appsettings.json` — built-in defaults (do not edit)
2. `appsettings.{ENVIRONMENT}.json` — environment-specific overrides
3. Environment variables
4. Command-line arguments

### Recommended Approach

**Linux:** Use environment variables in the systemd unit file or create `/etc/dotnetcloud/appsettings.Production.json`.

**Windows:** Create `appsettings.Production.json` in the server directory or set environment variables on the Windows Service.

**Docker:** Use environment variables in `docker-compose.yml` or mount a config file.

### Environment Variable Naming

ASP.NET Core uses `__` (double underscore) as a section separator:

```bash
# appsettings.json:  { "Kestrel": { "HttpPort": 5080 } }
# Environment var:
export Kestrel__HttpPort=8080
```

---

## Connection Strings

### PostgreSQL (Recommended)

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=localhost;Port=5432;Database=dotnetcloud;Username=dotnetcloud;Password=your-password;Include Error Detail=true"
  }
}
```

| Parameter              | Default       | Description                                            |
| ---------------------- | ------------- | ------------------------------------------------------ |
| `Host`                 | `localhost`   | Database server hostname                               |
| `Port`                 | `5432`        | PostgreSQL port                                        |
| `Database`             | `dotnetcloud` | Database name                                          |
| `Username`             | —             | Database user                                          |
| `Password`             | —             | Database password                                      |
| `Include Error Detail` | `false`       | Include query details in errors (dev only)             |
| `Pooling`              | `true`        | Enable connection pooling                              |
| `Maximum Pool Size`    | `100`         | Max connections in pool                                |
| `SSL Mode`             | `Prefer`      | TLS mode: `Disable`, `Prefer`, `Require`, `VerifyFull` |

### SQL Server

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=localhost;Database=dotnetcloud;User Id=dotnetcloud;Password=your-password;TrustServerCertificate=True"
  }
}
```

**Windows Authentication:**

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=localhost;Database=dotnetcloud;Trusted_Connection=True;TrustServerCertificate=True"
  }
}
```

### MariaDB

MariaDB is **not supported**. The `DatabaseProvider` enum and the setup wizard offer only PostgreSQL
and SQL Server.

---

## Kestrel (Web Server)

```json
{
  "Kestrel": {
    "HttpPort": 5080,
    "HttpsPort": 5443,
    "EnableHttps": true,
    "EnableHttp2": true,
    "MaxRequestBodySize": 52428800,
    "RequestHeaderTimeoutSeconds": 30,
    "KeepAliveTimeoutSeconds": 120,
    "ListenAddresses": []
  }
}
```

| Setting                       | Default               | Description                                                                               |
| ----------------------------- | --------------------- | ----------------------------------------------------------------------------------------- |
| `HttpPort`                    | `5080`                | HTTP listening port                                                                       |
| `HttpsPort`                   | `5443`                | HTTPS listening port                                                                      |
| `EnableHttps`                 | `true`                | Enable HTTPS listener                                                                     |
| `EnableHttp2`                 | `true`                | Enable HTTP/2 protocol                                                                    |
| `MaxRequestBodySize`          | `52428800` (50 MB)    | Max request body size. Set to `0` for unlimited (recommended when using chunked uploads). |
| `RequestHeaderTimeoutSeconds` | `30`                  | Timeout for receiving request headers                                                     |
| `KeepAliveTimeoutSeconds`     | `120`                 | Keep-alive connection timeout                                                             |
| `ListenAddresses`             | `[]` (all interfaces) | Empty binds every interface (`ListenAnyIP`). Set `["127.0.0.1"]` to restrict to loopback. |

### Reverse Proxy Trust (Forwarded Headers)

DotNetCloud honors `X-Forwarded-For` and `X-Forwarded-Proto` only from trusted proxy addresses.
ASP.NET Core trusts loopback (`127.0.0.1`, `::1`) by default. When the reverse proxy runs on another
host, list its IP address(es) in `ReverseProxy:KnownProxies` (in the config file, or as environment
variables such as `ReverseProxy__KnownProxies__0` in `/etc/dotnetcloud/env`):

```json
{
  "reverseProxy": {
    "knownProxies": ["192.0.2.10"]
  }
}
```

- Entries must be valid IP addresses; blank or malformed entries are ignored.
- Headers from an address that is not listed are ignored (the real client IP and scheme are kept).
- `X-Forwarded-Host` is intentionally not trusted; configure the proxy to preserve the public
  `Host` header instead.

**Host filtering (`AllowedHosts`).** The shipped `appsettings.json` list is
`localhost;*.dotnetcloud.net;*.local`. At startup the server also adds the configured public domain
(`letsEncryptDomain`) and internal self-signed host (`selfSignedTlsHost`) from `config.json`, so
proxied requests that preserve the public `Host` header and internal-hostname health checks are
accepted. Add any other hostnames to `AllowedHosts` in `appsettings.json` or via the `AllowedHosts`
environment variable. Requests with an unlisted `Host` — including raw-IP URLs unless the IP is
listed — are rejected with `400 Bad Request - Invalid Hostname`.

### Restricting to Loopback

By default, Kestrel listens on **all interfaces** (`ListenAnyIP`). To restrict it to loopback (for
example when a reverse proxy is the only entry point):

```json
{
  "Kestrel": {
    "ListenAddresses": ["127.0.0.1"]
  }
}
```

Or via environment variable:

```bash
export ASPNETCORE_URLS="http://0.0.0.0:5080;https://0.0.0.0:5443"
```

### TLS Certificate (Direct Kestrel)

When running without a reverse proxy:

```json
{
  "Kestrel": {
    "EnableHttps": true,
    "CertificatePath": "/etc/letsencrypt/live/cloud.example.com/fullchain.pfx",
    "CertificatePassword": "pfx-password"
  }
}
```

Direct Kestrel hosting expects a PFX file (path + password). To use PEM files from Let's Encrypt,
convert them first: `openssl pkcs12 -export -out fullchain.pfx -inkey privkey.pem -in fullchain.pem`.

### Setup Wizard HTTPS Modes (System Installs)

When you run `dotnetcloud setup`, HTTPS mode choices are persisted in `/etc/dotnetcloud/config.json` (Linux system installs).

#### Public internet mode (Let's Encrypt)

```json
{
  "enableHttps": true,
  "useLetsEncrypt": true,
  "letsEncryptDomain": "cloud.example.com"
}
```

#### Private testing mode (self-signed)

```json
{
  "enableHttps": true,
  "useSelfSignedTls": true,
  "selfSignedTlsHost": "cloud.example.com",
  "tlsCertificatePath": "/etc/dotnetcloud/certs/dotnetcloud-selfsigned.pfx"
}
```

Behavior:

- The setup wizard generates the self-signed PFX certificate automatically.
- DotNetCloud then binds HTTPS using `tlsCertificatePath`.
- Browsers/clients must trust the certificate to avoid warnings.

#### Existing certificate file mode

```json
{
  "enableHttps": true,
  "useLetsEncrypt": false,
  "useSelfSignedTls": false,
  "tlsCertificatePath": "/path/to/your/certificate.pfx"
}
```

---

## Authentication

```json
{
  "Auth": {
    "AccessTokenLifetimeMinutes": 60,
    "RefreshTokenLifetimeDays": 14
  }
}
```

| Setting                      | Default | Description                                                    |
| ---------------------------- | ------- | -------------------------------------------------------------- |
| `AccessTokenLifetimeMinutes` | `60`    | Access token validity in minutes                               |
| `RefreshTokenLifetimeDays`   | `7`     | Refresh token validity in days (`appsettings.json` ships `14`) |

Token signing keys are managed by OpenIddict. In development, ephemeral keys are used. In production, keys are persisted in the database automatically.

### External OAuth2 Providers

External identity providers are **not implemented yet**. There are no `Authentication:Google` /
`Authentication:GitHub` configuration sections or handlers in the codebase; the external-login
endpoints are placeholders.

### Built-In OIDC Client Seeding (First-Party Desktop)

On startup, DotNetCloud seeds required first-party OpenIddict applications if they do not already exist.
This currently includes the desktop SyncTray public client used for OAuth2 Authorization Code + PKCE.

| Property         | Value                                                              |
| ---------------- | ------------------------------------------------------------------ |
| `client_id`      | `dotnetcloud-desktop`                                              |
| `client_type`    | `public`                                                           |
| Redirect URI     | `http://localhost:52701/oauth/callback`                            |
| Grant types      | `authorization_code`, `refresh_token`                              |
| Response type    | `code`                                                             |
| Required feature | `PKCE`                                                             |
| Default scopes   | `openid`, `offline_access`, `profile`, `files:read`, `files:write` |

Operational notes:

- Seeding runs during server startup database initialization.
- If `dotnetcloud-desktop` already exists, it is left unchanged.
- If it is missing (for example after a manual DB cleanup), it is recreated automatically on next successful startup.

---

## CORS

```json
{
  "Cors": {
    "AllowedOrigins": [],
    "AllowedMethods": [
      "GET",
      "POST",
      "PUT",
      "PATCH",
      "DELETE",
      "OPTIONS",
      "HEAD"
    ],
    "AllowedHeaders": [
      "Authorization",
      "Content-Type",
      "Accept",
      "X-Requested-With",
      "X-Api-Version"
    ],
    "ExposedHeaders": [
      "X-Api-Version",
      "X-Api-Deprecated",
      "X-RateLimit-Limit",
      "X-RateLimit-Remaining",
      "X-RateLimit-Reset",
      "Retry-After"
    ],
    "AllowCredentials": true,
    "PreflightMaxAgeSeconds": 600
  }
}
```

| Setting                  | Default            | Description                                                            |
| ------------------------ | ------------------ | ---------------------------------------------------------------------- |
| `AllowedOrigins`         | `[]` (all origins) | Restrict to specific origins. Example: `["https://cloud.example.com"]` |
| `AllowCredentials`       | `true`             | Allow cookies and auth headers in cross-origin requests                |
| `PreflightMaxAgeSeconds` | `600`              | Cache preflight responses for 10 minutes                               |

### Production Recommendation

Lock down CORS to your domain:

```json
{
  "Cors": {
    "AllowedOrigins": ["https://cloud.example.com"]
  }
}
```

---

## Rate Limiting

```json
{
  "RateLimiting": {
    "Enabled": true,
    "GlobalPermitLimit": 100,
    "GlobalWindowSeconds": 60,
    "AuthenticatedPermitLimit": 10000,
    "AuthenticatedWindowSeconds": 60,
    "IncludeHeaders": true,
    "QueueLimit": 0,
    "ModuleLimits": {}
  }
}
```

| Setting                    | Default | Description                                                   |
| -------------------------- | ------- | ------------------------------------------------------------- |
| `Enabled`                  | `true`  | Enable rate limiting                                          |
| `GlobalPermitLimit`        | `100`   | Max requests per window (anonymous)                           |
| `GlobalWindowSeconds`      | `60`    | Window size in seconds                                        |
| `AuthenticatedPermitLimit` | `10000` | Max requests per window (authenticated)                       |
| `IncludeHeaders`           | `true`  | Include `X-RateLimit-*` headers in responses                  |
| `QueueLimit`               | `0`     | Requests to queue when limit reached (0 = reject immediately) |
| `ModuleLimits`             | `{}`    | Per-module overrides                                          |

### Per-Module Rate Limits

```json
{
  "RateLimiting": {
    "ModuleLimits": {
      "files": {
        "PermitLimit": 300,
        "WindowSeconds": 60
      },
      "chat": {
        "PermitLimit": 500,
        "WindowSeconds": 60
      }
    }
  }
}
```

---

## SignalR (Real-Time)

```json
{
  "SignalR": {
    "HubPath": "/hubs/core",
    "KeepAliveIntervalSeconds": 15,
    "ClientTimeoutSeconds": 300,
    "HandshakeTimeoutSeconds": 15,
    "MaximumParallelInvocationsPerClient": 10,
    "MaximumReceiveMessageSize": 524288,
    "MaxConnections": 0,
    "EnableDetailedErrors": false,
    "WebSocketKeepAliveSeconds": 30,
    "EnableWebSockets": true,
    "EnableServerSentEvents": true,
    "EnableLongPolling": true,
    "PresenceCleanupIntervalSeconds": 60
  }
}
```

| Setting                          | Default           | Description                                        |
| -------------------------------- | ----------------- | -------------------------------------------------- |
| `HubPath`                        | `/hubs/core`      | URL path for the SignalR hub                       |
| `KeepAliveIntervalSeconds`       | `15`              | Server-side keep-alive ping interval               |
| `ClientTimeoutSeconds`           | `300`             | Disconnect client after this period of silence     |
| `MaximumReceiveMessageSize`      | `524288` (512 KB) | Max message size from clients                      |
| `MaxConnections`                 | `0` (unlimited)   | Max concurrent WebSocket connections               |
| `EnableDetailedErrors`           | `false`           | Send detailed error messages to clients (dev only) |
| `PresenceCleanupIntervalSeconds` | `60`              | How often to clean up stale presence entries       |

---

## Logging (Serilog)

```json
{
  "Serilog": {
    "ConsoleMinimumLevel": "Information",
    "FileMinimumLevel": "Information",
    "FilePath": "logs/dotnetcloud-.log",
    "RollingDaily": true,
    "RetainedFileCountLimit": 31,
    "FileSizeLimitBytes": 104857600,
    "UseStructuredFormat": true,
    "ExcludedModules": [],
    "ModuleLogLevels": {}
  }
}
```

| Setting                  | Default                 | Description                                 |
| ------------------------ | ----------------------- | ------------------------------------------- |
| `ConsoleMinimumLevel`    | `Information`           | Minimum level for console output            |
| `FileMinimumLevel`       | `Information`           | Minimum level for file output               |
| `FilePath`               | `logs/dotnetcloud-.log` | Log file path (date appended automatically) |
| `RollingDaily`           | `true`                  | Create a new log file each day              |
| `RetainedFileCountLimit` | `31`                    | Keep 31 days of log files                   |
| `FileSizeLimitBytes`     | `104857600` (100 MB)    | Max log file size before rolling            |
| `UseStructuredFormat`    | `true`                  | JSON structured logging                     |
| `ExcludedModules`        | `[]`                    | Module names to exclude from logging        |
| `ModuleLogLevels`        | `{}`                    | Per-module minimum levels                   |

### Per-Module Log Levels

```json
{
  "Serilog": {
    "ModuleLogLevels": {
      "files": "Debug",
      "chat": "Information",
      "Microsoft.EntityFrameworkCore": "Warning"
    }
  }
}
```

### Production Recommendation

```json
{
  "Serilog": {
    "ConsoleMinimumLevel": "Warning",
    "FileMinimumLevel": "Information",
    "FilePath": "/var/log/dotnetcloud/dotnetcloud-.log",
    "RetainedFileCountLimit": 90,
    "UseStructuredFormat": true
  }
}
```

---

## Telemetry (OpenTelemetry)

```json
{
  "Telemetry": {
    "ServiceName": "DotNetCloud",
    "ServiceVersion": "0.7.5",
    "EnableMetrics": true,
    "EnableTracing": true,
    "EnableConsoleExporter": false,
    "EnablePrometheusExporter": false,
    "OtlpEndpoint": "",
    "AdditionalSources": [],
    "AdditionalMeters": []
  }
}
```

| Setting                    | Default | Description                                                  |
| -------------------------- | ------- | ------------------------------------------------------------ |
| `EnableMetrics`            | `true`  | Collect and export metrics                                   |
| `EnableTracing`            | `true`  | Collect distributed traces                                   |
| `EnableConsoleExporter`    | `false` | Export to console (dev only)                                 |
| `EnablePrometheusExporter` | `false` | Expose `/metrics` endpoint for Prometheus                    |
| `OtlpEndpoint`             | `""`    | OTLP collector endpoint (e.g., `http://otel-collector:4317`) |

### Prometheus Setup

```json
{
  "Telemetry": {
    "EnablePrometheusExporter": true
  }
}
```

Metrics are available at `http://localhost:5080/metrics`.

Add to `prometheus.yml`:

```yaml
scrape_configs:
  - job_name: dotnetcloud
    static_configs:
      - targets: ["localhost:5080"]
    metrics_path: /metrics
```

---

## API Versioning

```json
{
  "ApiVersioning": {
    "CurrentVersion": "1",
    "MinimumVersion": "1",
    "DeprecatedVersions": [],
    "RoutePrefix": "api/v{version}"
  }
}
```

All API endpoints are versioned under `/api/v1/`. When breaking changes are introduced, a new version is added and old versions are marked deprecated.

---

## Security Headers

```json
{
  "Security": {
    "SecurityHeaders": {
      "ContentSecurityPolicy": "default-src 'self'",
      "XFrameOptions": "SAMEORIGIN"
    }
  }
}
```

These headers are applied to all responses by the `SecurityHeadersMiddleware`. Additional headers (`X-Content-Type-Options`, `Strict-Transport-Security`) are added automatically.

### Collabora CSP Exception

When Collabora is enabled, the Content-Security-Policy must allow framing from the Collabora server:

```json
{
  "Security": {
    "SecurityHeaders": {
      "ContentSecurityPolicy": "default-src 'self'; frame-src 'self' https://collabora.example.com"
    }
  }
}
```

---

## Security Cookies (Development Only)

```json
{
  "Security": {
    "AllowInsecureCookies": false
  }
}
```

By default both the Identity application cookie and the antiforgery cookie are issued with
`CookieSecurePolicy.Always`, so the browser only ever sends them over HTTPS. A local instance served over
plain `http://` cannot sign in under that policy: the browser drops the cookie, and Blazor's
`<AntiforgeryToken>` component throws because it refuses to render a Secure-only token for a non-HTTPS
request.

`Security:AllowInsecureCookies` relaxes **both** cookies to `CookieSecurePolicy.SameAsRequest`:

| Value                 | Identity cookie | Antiforgery cookie | Intended use                                                                                                                                  |
| --------------------- | --------------- | ------------------ | --------------------------------------------------------------------------------------------------------------------------------------------- |
| `false` (**default**) | `Always`        | `Always`           | Every deployment. Behind a reverse proxy TLS is terminated at the proxy, but the app still sees `https`, so the cookies stay `Secure`.        |
| `true`                | `SameAsRequest` | `SameAsRequest`    | Local development over plain `http://` only. `appsettings.Development.json` sets this so `dotnet run` on `http://localhost:5080` can sign in. |

> ⚠️ **Never enable this in a production deployment.** With it on, a cookie issued over HTTP is sent
> without the `Secure` flag and can be captured on the wire. Application Insights/HTTP logging will not
> warn you — the downgrade is silent.

Environment variable equivalent: `Security__AllowInsecureCookies=true`.

---

## System Settings (Admin Dashboard)

System settings are managed through the Admin Dashboard at `/admin/settings` or via the REST API at `PUT /api/v1/core/admin/settings/{module}/{key}`. They are stored in the database and persist across server restarts.

All core system settings belong to the `dotnetcloud.core` module.

### Closed System Mode

**Setting key:** `ClosedSystemEnabled`  
**Module:** `dotnetcloud.core`  
**Default:** `false`

When enabled, self-registration is disabled and only administrators can create user accounts. New admin-created accounts are forced to change their password on first login.

| Value               | Effect                                                |
| ------------------- | ----------------------------------------------------- |
| `"false"` (default) | Open registration — anyone can sign up                |
| `"true"`            | Closed registration — only admins can create accounts |

**Mutual exclusion:** Closed System Mode cannot be enabled simultaneously with Demo Mode. Attempting to do so returns a validation error.

**Setting it via API:**

```bash
curl -X PUT "https://localhost:5443/api/v1/core/admin/settings/dotnetcloud.core/ClosedSystemEnabled" \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"value": "true", "description": "Disable self-registration"}'
```

---

### Demo Mode (Trial Accounts)

**Setting key:** `DemoModeEnabled`  
**Module:** `dotnetcloud.core`  
**Default:** `false`

When enabled, new self-registered accounts become **trial accounts** with the following restrictions:

| Restriction          | Detail                                                      |
| -------------------- | ----------------------------------------------------------- |
| **Storage quota**    | 10 MB (10,485,760 bytes)                                    |
| **Email sending**    | Blocked — demo users cannot send emails                     |
| **Account lifetime** | 5 days from creation                                        |
| **Auto-deletion**    | Expired accounts are permanently deleted with all data      |
| **Concurrent limit** | 50 enabled, unexpired demo accounts at once (configurable)  |
| **UI banner**        | Non-dismissible banner on every page showing days remaining |

**Key behaviors:**

- **Only self-registered users** become demo users. Admin-created accounts are **always exempt**.
- **Disabling Demo Mode** does NOT upgrade existing demo users — they stay restricted until expiry.
- **No upgrade path** — demo accounts cannot be converted to full accounts within the trial period.

**Days-remaining banner styling:**

| Days Left        | Banner Style                                                |
| ---------------- | ----------------------------------------------------------- |
| 3–5 days         | Informational (blue) — "⏳ Demo Account — X days remaining" |
| 2 days           | Warning (amber) — "🟡 Demo Account — 2 days remaining"      |
| 1 day            | Danger (red) — "🔴 Demo Account — 1 day remaining"          |
| 0 days (expired) | Danger (red) — "⚠️ Your demo account has expired"           |

**Mutual exclusion:** Demo Mode cannot be enabled simultaneously with Closed System Mode. Attempting to do so returns a validation error.

**Demo account limit (`DemoMaxActiveAccounts`):**

At most **50** enabled, unexpired demo accounts may exist at the same time. Once every slot is taken, new demo sign-ups (web form and API) are refused with a friendly message that explains demo accounts are deleted 5 days after creation and when the next spot opens up. Expired or disabled demo accounts do not occupy a slot. The limit is editable by an administrator on **Admin → Settings → Demo accounts**.

| Field    | Value                                                  |
| -------- | ------------------------------------------------------ |
| Key      | `DemoMaxActiveAccounts`                                |
| Module   | `dotnetcloud.core`                                     |
| Default  | `50` (clamped 1–10000)                                 |
| Effect   | Applies immediately to the next demo registration — no restart needed |

```bash
curl -X PUT "https://localhost:5443/api/v1/core/admin/settings/dotnetcloud.core/DemoMaxActiveAccounts" \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"value": "50", "description": "Maximum active demo accounts"}'
```

**Setting it via API:**

```bash
curl -X PUT "https://localhost:5443/api/v1/core/admin/settings/dotnetcloud.core/DemoModeEnabled" \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"value": "true", "description": "Enable trial accounts"}'
```

**Cleanup service:**

The `DemoAccountCleanupService` runs every hour and deletes demo accounts older than 5 days. Deletion cascades: the `UserDeletedEvent` triggers the Files module to clean up all user data (quotas, sync devices, file nodes, physical storage).

**Monitoring:**

The cleanup service reports to the `IBackgroundServiceTracker`. Check its status via:

```bash
curl "https://localhost:5443/api/v1/core/admin/health" \
  -H "Authorization: Bearer $TOKEN"
```

Look for `"Demo Account Cleanup"` in the background services status.

---

### Administrator Email Notifications

**Module:** `dotnetcloud.core`  
**Keys:** `AdminEmail:*` (see [Administrator Email Notifications](../EMAIL_NOTIFICATIONS.md))

Administrator notification emails (new user, user deleted, backup result, database availability)
are configured **in the admin UI at `/admin/email-notifications`**, not in `appsettings.json`. The
SMTP host, port, security, username, password, From address/name and base URL are stored in
`SystemSettings` (module `dotnetcloud.core`) and are the source of truth once saved.

- **No `Smtp:` section is required.** The legacy `Smtp` configuration section is only a fallback
  when no `AdminEmail:Host` is stored.
- `AdminEmail:Password` is stored encrypted and is write-only: the generic settings API rejects
  `PUT`/`DELETE` on it (`400 SETTING_FIXED`) and the generic settings list omits the row. Use the
  dedicated `GET`/`PUT /api/v1/core/admin/email-notifications` endpoints instead.
- The master switch `AdminEmail:Enabled` defaults to `false`; while off, every event is a silent
  no-op. The **Send test email** button still works while the switch is off, as long as SMTP is
  configured.
- `AdminEmail:DailyRelayLimit` (default `500`, `0` = no limit) caps recipients per **rolling
  24-hour** window to match your SMTP provider's daily relay quota (one recipient = one relay).
  The internal `AdminEmail:RelayUsage` counter row is hidden from the generic settings API.

Full operator guide: [Administrator Email Notifications](../EMAIL_NOTIFICATIONS.md).

---

## Files Module

See [Files Module Configuration](../CONFIGURATION.md) for the complete reference. Key settings:

```json
{
  "Files": {
    "StoragePath": "/var/lib/dotnetcloud/storage",
    "Quota": {
      "DefaultQuotaBytes": 10737418240,
      "WarnAtPercent": 80.0,
      "CriticalAtPercent": 95.0
    },
    "TrashRetention": {
      "RetentionDays": 30
    },
    "Collabora": {
      "Enabled": false,
      "ServerUrl": "",
      "WopiBaseUrl": ""
    }
  }
}
```

---

## Chat Module

Chat message limits, attachment limits and the retention/archiving policy are **system settings,
not static configuration** — edit them at `/admin/chat` (see `docs/admin/CHAT.md`). They are stored
per key under module `dotnetcloud.chat` in the core `SystemSettings` table.

The `Chat` section in configuration is only a **fallback** for a standalone module host, and is
consulted only for keys that have no database row:

```json
{
  "Chat": {
    "Limits": {
      "MaxMessageLength": 10000,
      "MaxMessagesPerChannel": 0,
      "MaxAttachmentsPerMessage": 10,
      "MaxAttachmentsPerChannel": 0,
      "MaxAttachmentSizeMb": 10,
      "MaxAttachmentStoragePerChannelMb": 0
    },
    "Retention": {
      "Enabled": false,
      "MessageLifetimeDays": 0,
      "Mode": "Archive",
      "ArchiveAttachments": true,
      "SweepIntervalMinutes": 60
    }
  }
}
```

The remaining `Chat` sub-sections in this file (`Push`, `IceServers`, `LiveKit`) are static
configuration and must be set here (or via environment variables), not in the admin UI.

---

## Video Module

Key settings for the Video module:

```json
{
  "Video": {
    "Enrichment": {
      "TmdbApiKey": ""
    }
  }
}
```

| Setting                       | Type   | Default         | Description                                                                                                                                        |
| ----------------------------- | ------ | --------------- | -------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Video:Enrichment:TmdbApiKey` | string | `""` (disabled) | TMDB API v3 key for movie metadata and poster art lookup. Enrichment is **off until a key is set**. Register at https://www.themoviedb.org/signup. |

The Video module uses [TMDB](https://www.themoviedb.org/) (The Movie Database) to automatically fetch movie posters, descriptions, ratings, genres, and release dates. Enrichment runs in the background after library scans, but only when `Video:Enrichment:TmdbApiKey` is set. No default key ships with the installer.

---

## Environment Variable Reference

Quick reference for the most common settings configured via environment variables:

| Variable                               | Example                         | Description                                                                                                                                                     |
| -------------------------------------- | ------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `ASPNETCORE_ENVIRONMENT`               | `Production`                    | Set to `Production` in production                                                                                                                               |
| `ASPNETCORE_URLS`                      | `http://0.0.0.0:5080`           | Override listen URLs                                                                                                                                            |
| `ConnectionStrings__DefaultConnection` | `Host=...`                      | Database connection string                                                                                                                                      |
| `Kestrel__HttpPort`                    | `5080`                          | HTTP port                                                                                                                                                       |
| `Kestrel__EnableHttps`                 | `false`                         | Disable HTTPS (when behind reverse proxy)                                                                                                                       |
| `DOTNETCLOUD_DATA_DIR`                 | `/app/data` (Docker)            | Persistent data directory: file storage, login/OIDC keys, certificates, default-user-content template. The Docker image sets `/app/data`; mount a volume there. |
| `Files__StoragePath`                   | `/app/data/storage`             | File storage directory (defaults to `${DOTNETCLOUD_DATA_DIR}/storage`)                                                                                          |
| `Serilog__FilePath`                    | `/var/log/dotnetcloud/dnc-.log` | Log file path                                                                                                                                                   |
| `Serilog__FileMinimumLevel`            | `Information`                   | File log level                                                                                                                                                  |
| `Telemetry__EnablePrometheusExporter`  | `true`                          | Enable Prometheus metrics                                                                                                                                       |
| `RateLimiting__Enabled`                | `true`                          | Enable rate limiting                                                                                                                                            |
| `Security__AllowInsecureCookies`       | `false`                         | Allow `SameAsRequest` cookies for a plain-http dev instance. Never `true` in production.                                                                        |
| `Cors__AllowedOrigins__0`              | `https://cloud.example.com`     | First allowed CORS origin                                                                                                                                       |
| `Files__Collabora__Enabled`            | `true`                          | Enable Collabora                                                                                                                                                |
| `Files__Collabora__ServerUrl`          | `https://collabora:9980`        | Collabora server URL                                                                                                                                            |
| `Video__Enrichment__TmdbApiKey`        | `""` (disabled)                 | TMDB API key. Enrichment stays off until set.                                                                                                                   |

---

## Related Documentation

- [Installation Guide](INSTALLATION.md)
- [Upgrading DotNetCloud](UPGRADING.md)
- [Files Module Configuration](../CONFIGURATION.md)
- [Collabora Administration](../COLLABORA.md)
- [Architecture Overview](../../architecture/ARCHITECTURE.md)
- [Observability Guide](../../architecture/observability.md)
