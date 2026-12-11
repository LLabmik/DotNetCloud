# Authentication & Authorization

> **Purpose:** Detailed documentation of DotNetCloud authentication flows  
> **Stack:** ASP.NET Core Identity + OpenIddict (OAuth2/OIDC)  
> **Last Updated:** 2026-03-07

---

## Table of Contents

1. [Architecture Overview](#architecture-overview)
2. [Authentication Flows by Client](#authentication-flows-by-client)
3. [User Registration](#user-registration)
4. [Username/Password Login](#usernamepassword-login)
5. [Multi-Factor Authentication](#multi-factor-authentication)
6. [Token Lifecycle](#token-lifecycle)
7. [External Provider Login](#external-provider-login)
8. [Password Management](#password-management)
9. [Authorization & Permissions](#authorization--permissions)
10. [Security Considerations](#security-considerations)

---

## Architecture Overview

DotNetCloud uses a two-layer authentication stack:

| Layer                  | Technology                           | Purpose                                                                        |
| ---------------------- | ------------------------------------ | ------------------------------------------------------------------------------ |
| **User/role storage**  | ASP.NET Core Identity                | User management, password hashing, MFA TOTP, lockout, email confirmation       |
| **OAuth2/OIDC server** | OpenIddict (Apache 2.0)              | Issues access/refresh/ID tokens; authorization code + PKCE; client credentials |
| **Federation**         | ASP.NET Core External Authentication | Sign in with Google, Microsoft, GitHub; enterprise SAML/OIDC                   |
| **MFA**                | Identity TOTP + Fido2NetLib          | Authenticator apps + hardware keys/passkeys                                    |

### Why OpenIddict

OpenIddict is Apache 2.0 licensed (free for all uses). Duende IdentityServer requires a paid license for production revenue over $1M, which is incompatible with an open-source project that users self-host.

---

## Authentication Flows by Client

| Client Type          | Flow                                   | Details                                              |
| -------------------- | -------------------------------------- | ---------------------------------------------------- |
| **Blazor Web UI**    | Cookie-based session via OpenIddict    | Server-side session, no client-side token storage    |
| **Avalonia Desktop** | OAuth2 Authorization Code + PKCE       | Opens system browser for login                       |
| **Android MAUI**     | OAuth2 Authorization Code + PKCE       | Chrome Custom Tab for login                          |
| **Sync Service**     | Refresh token (long-lived)             | Initial auth via PKCE, then persistent refresh token |
| **Third-party apps** | OAuth2 Client Credentials or Auth Code | Standard OAuth2 flows                                |

---

## User Registration

### Flow

```
Client                          Server
  │                               │
  │  POST /api/v1/core/auth/register
  │  { username, email?, password, displayName }
  │─────────────────────────────► │
  │                               │── Validate input
  │                               │── Check email uniqueness (when email set)
  │                               │── Hash password (ASP.NET Core Identity)
  │                               │── Create ApplicationUser
  │                               │── Assign default roles
  │  200 { userId, email }        │
  │◄───────────────────────────── │
```

### Validation Rules

- **Username:** Required; may contain letters, digits, `-`, `.`, `_` only. `@`/`+` are rejected so a username can never look like an email address. Must be unique.
- **Email:** Optional; when set it must be a valid, unique email address. Omitted/blank emails are stored as `null`.
- **Password:** Must meet ASP.NET Core Identity requirements (uppercase, lowercase, digit, special character, minimum length)
- **Display Name:** Required, non-empty string

### Error Responses

| Code                  | HTTP Status | Cause                                                       |
| --------------------- | ----------- | ----------------------------------------------------------- |
| `VALIDATION_ERROR`    | 400         | Input validation failed                                     |
| `REGISTRATION_FAILED` | 400         | Username/email already in use or other constraint violation |

---

## Username/Password Login

### Flow (Without MFA)

```
Client                          Server
  │                               │
  │  POST /api/v1/core/auth/login
  │  { username, password }
  │─────────────────────────────► │
  │                               │── Validate credentials (Identity)
  │                               │── Check account lockout
  │                               │── Check MFA requirement
  │  200 { userId, displayName,   │
  │        tokenType: "Bearer" }  │
  │◄───────────────────────────── │
```

Login validates credentials and returns identity only. Obtain real tokens from
`POST /connect/token` (authorization code + PKCE, or refresh token grant).

### Flow (With MFA)

```
Client                          Server
  │                               │
  │  POST /api/v1/core/auth/login
  │  { username, password }
  │─────────────────────────────► │
  │                               │── Validate credentials ✓
  │                               │── Detect MFA enabled
  │  202 { code: "MFA_REQUIRED" } │
  │◄───────────────────────────── │
  │                               │
  │  POST /api/v1/core/auth/login
  │  { username, password, totpCode }
  │─────────────────────────────► │
  │                               │── Verify TOTP code
  │  200 { userId, displayName }  │
  │◄───────────────────────────── │
```

Complete MFA by re-posting `/login` with `totpCode`. The `/mfa/totp/verify` endpoint is used to
**enable** TOTP for an authenticated user, not to complete a login challenge.

### Error Responses

| Code                       | HTTP Status | Cause                                                                                                                        |
| -------------------------- | ----------- | ---------------------------------------------------------------------------------------------------------------------------- |
| `INVALID_CREDENTIALS`      | 401         | Wrong username/password, disabled or locked account, or invalid TOTP                                                         |
| `MFA_REQUIRED`             | 202         | Valid credentials but a TOTP code is required                                                                                |
| `MFA_SETUP_REQUIRED`       | 403         | An administrator requires TOTP for all users and this account has not enrolled yet — sign in through the web UI to set it up |
| `PASSWORD_CHANGE_REQUIRED` | 403         | Closed-system account must change password first                                                                             |

---

## Multi-Factor Authentication

### Supported Methods

| Method               | Status         | Description                                                      |
| -------------------- | -------------- | ---------------------------------------------------------------- |
| **TOTP**             | ✅ Implemented | Time-based one-time password (authenticator apps)                |
| **Passkeys (FIDO2)** | 🔲 Skeleton    | WebAuthn/FIDO2 hardware keys (entity ready, integration pending) |
| **Backup Codes**     | ✅ Implemented | One-time recovery codes (stored as SHA-256 hashes)               |

### TOTP Setup Flow

```
Client                          Server
  │                               │
  │  POST /api/v1/core/auth/mfa/totp/setup
  │─────────────────────────────► │
  │                               │── Generate shared key
  │                               │── Create provisioning URI
  │  200 { sharedKey, qrCodeUri } │
  │◄───────────────────────────── │
  │                               │
  │  [User scans QR code with     │
  │   authenticator app]          │
  │                               │
  │  POST /api/v1/core/auth/mfa/totp/verify
  │  { code: "123456" }
  │─────────────────────────────► │
  │                               │── Verify code matches shared key
  │                               │── Enable MFA on user account
  │  200 { verified }             │
  │◄───────────────────────────── │
```

### Backup Codes

Generate 10 one-time backup codes for account recovery when the authenticator app is unavailable:

```
GET /api/v1/core/auth/mfa/backup-codes
```

Codes are shown **once** and stored as SHA-256 hashes in the database.

### User Self-Service (when no administrator policy applies)

`GET /api/v1/core/auth/mfa/status` returns the caller's current state:

| Field                       | Meaning                                                                         |
| --------------------------- | ------------------------------------------------------------------------------- |
| `isMfaEnabled`              | TOTP is currently active for the account                                        |
| `hasPreviousAuthenticator`  | An authenticator key exists (for example after disabling) and can be reused     |
| `recoveryCodesRemaining`    | Unused backup codes                                                             |
| `isMfaRequiredForAllUsers`  | An administrator requires TOTP for everyone — enrollment is mandatory and cannot be turned off |

When the policy is off the user may disable TOTP with `POST /api/v1/core/auth/mfa/totp/disable`.
The authenticator key is **kept** so the user can re-enable with the entry already in their
authenticator app. To discard that configuration and start over, request a new key with
`POST /api/v1/core/auth/mfa/totp/setup?regenerate=true` — this also deletes the old backup codes
and is rejected with `MFA_ALREADY_ENABLED` while MFA is still enabled.

---

## Token Lifecycle

### Token Types

| Token             | Lifetime                                             | Storage                                         |
| ----------------- | ---------------------------------------------------- | ----------------------------------------------- |
| **Access Token**  | Short-lived (default: 1 hour)                        | Client memory or `Authorization: Bearer` header |
| **Refresh Token** | Long-lived (default: 7 days; shipped config sets 14) | Client secure storage                           |
| **ID Token**      | Short-lived                                          | Client (OIDC identity claims)                   |

### First-Party Desktop OAuth Client (Auto-Registered)

The server auto-registers the desktop SyncTray OAuth client during startup if it is missing.

| Field                 | Value                                                              |
| --------------------- | ------------------------------------------------------------------ |
| `client_id`           | `dotnetcloud-desktop`                                              |
| `redirect_uri`        | `http://localhost:52701/oauth/callback`                            |
| `client_type`         | `public`                                                           |
| Required auth feature | PKCE (`S256`)                                                      |
| Enabled grants        | Authorization Code, Refresh Token                                  |
| Common scopes         | `openid`, `offline_access`, `profile`, `files:read`, `files:write` |

This supports local-loopback browser sign-in for desktop onboarding and ongoing sync authorization.

### Token Refresh Flow

```
Client                          Server
  │                               │
  │  POST /api/v1/core/auth/refresh
  │  { refreshToken }
  │─────────────────────────────► │
  │                               │── Validate refresh token
  │  200 { accessToken: "",      │
  │        refreshToken: "",      │
  │        expiresIn: 0 }         │
  │◄───────────────────────────── │
```

This endpoint validates only. Rotate tokens at `POST /connect/token` with
`grant_type=refresh_token`.

### Token Revocation

Tokens can be revoked via:

- **User logout:** `POST /api/v1/core/auth/logout`
- **Admin action:** Disabling a user account
- **OAuth2 revocation:** `POST /connect/revoke`

---

## External Provider Login

### Supported Providers

External providers are configured in `appsettings.json`. Common providers include:

- Google
- Microsoft
- GitHub

### Flow

```
Client                          Server                          Provider
  │                               │                               │
  │  GET /api/v1/core/auth/       │                               │
  │      external-login/{provider}│                               │
  │─────────────────────────────► │                               │
  │                               │── Build challenge URL          │
  │  302 → Provider Login Page    │                               │
  │◄──────────────────────────── │                               │
  │                               │                               │
  │  [User authenticates with     │                               │
  │   external provider]          │                               │
  │                               │                               │
  │  GET /api/v1/core/auth/external-callback                      │
  │  (with auth code from provider)                               │
  │─────────────────────────────► │                               │
  │                               │── Exchange code for tokens ──►│
  │                               │◄── User info ─────────────── │
  │                               │── Find or create local user   │
  │                               │── Issue DotNetCloud tokens     │
  │  200 { accessToken, ... }     │                               │
  │◄───────────────────────────── │                               │
```

---

## Password Management

### Change Password

Authenticated users can change their password:

```
POST /api/v1/core/auth/password/change
{ "currentPassword": "...", "newPassword": "..." }
```

### Forgot Password

Request a password reset email using either a username or an email address:

```
POST /api/v1/core/auth/password/forgot
{ "identifier": "Bill.Jones" }
```

> **Security:** This endpoint always returns `200 OK` regardless of whether the account exists, to prevent account enumeration.
> If the matched account has no email on file, no reset link is sent — the user must contact their administrator.

### Reset Password

Complete the reset using the token delivered by email:

```
POST /api/v1/core/auth/password/reset
{ "username": "Bill.Jones", "token": "...", "newPassword": "..." }
```

---

## Authorization & Permissions

### Role-Based Access Control

DotNetCloud uses role-based authorization with ASP.NET Core Identity roles.

| Role    | Description          | Privileges                                   |
| ------- | -------------------- | -------------------------------------------- |
| `admin` | System administrator | Full access to all admin endpoints           |
| `user`  | Standard user        | Access to own profile and authorized modules |

### Authorization Policies

| Policy                 | Description               | Applied To                               |
| ---------------------- | ------------------------- | ---------------------------------------- |
| `RequireAdmin`         | Requires the `admin` role | Admin endpoints (`/api/v1/core/admin/*`) |
| `RequireAuthenticated` | Requires a valid token    | User endpoints, MFA, device management   |

### CallerContext

Every authenticated request builds a `CallerContext` that flows through the system:

```csharp
public record CallerContext(
    Guid UserId,
    IReadOnlyList<string> Roles,
    CallerType Type  // User, System, or Module
);
```

This context is used by:

- Capability tier enforcement (module permissions)
- Event bus filtering
- Audit logging

---

## Security Considerations

### Password Storage

Passwords are hashed using ASP.NET Core Identity's default hasher (PBKDF2 with HMAC-SHA256, 100k iterations).

### Account Lockout

After configurable failed login attempts, the account is locked for a configurable duration. Lockout settings are in `appsettings.json`.

### Token Security

- Access tokens are **JWT** format (default in OpenIddict 5.x)
- Development uses **ephemeral signing keys** (auto-generated on each restart)
- Production requires configured signing keys (RSA or ECDSA)

### Anti-Enumeration

- Registration does not reveal whether an email is already registered (returns generic error)
- Password reset always returns success regardless of email existence

### OIDC Discovery

The standard discovery document is available at:

```
GET /.well-known/openid-configuration
```

This exposes supported grant types, scopes, endpoints, and signing keys.

---

**See also:**

- [API Endpoint Reference](README.md)
- [Response Format](RESPONSE_FORMAT.md)
- [Error Handling](ERROR_HANDLING.md)
- [Architecture Overview](../architecture/ARCHITECTURE.md)
