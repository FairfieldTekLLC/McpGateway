# HQ.MCPGateway Setup Guide (Start to Finish)

This document is a full, end-to-end setup guide for **HQ.MCPGateway** in a new environment.

It covers:
- infrastructure prerequisites
- first-run setup wizard and the `ConfigComplete` flag
- trusted proxy (forwarded headers) configuration
- database and migrations
- Microsoft Entra app setup
- certificates (OpenIddict + Data Protection + optional AzureAd client certificate)
- application configuration
- running and validating the app
- registering MCP servers
- discovering tools
- granting tools to users
- OAuth dynamic registration and client flows

---

## 1) What this project does

`HQ.MCPGateway` is an ASP.NET Core MVC application that:

1. Hosts an MCP-compatible endpoint at `POST /mcp`.
2. Proxies tool calls to downstream MCP servers.
3. Enforces per-user tool grants.
4. Uses Entra sign-in for the admin/web experience.
5. Runs an internal OAuth authorization/token service (OpenIddict) for clients.
6. Supports optional dynamic OAuth client registration with shared-key protection.

---

## 2) Prerequisites

### Software
- .NET SDK **10.x**
- SQL Server (or Azure SQL compatible with EF Core SQL Server provider)
- Visual Studio 2026 or CLI tooling

### Access/Permissions you need
- SQL permissions to create/update schema in target DB
- OS permission to install/read certificates from certificate store (if using store-based certs)
- Entra permissions to create/configure app registration and delegated API permissions

### Network and DNS
- Public HTTPS URL for the gateway (for OAuth endpoints and callback URLs)
- If using upstream/downstream MCP services, outbound HTTPS connectivity to those targets

---

## 3) Clone/build basics

From solution root:

1. Restore packages
2. Build solution
3. Ensure `HQ.MCPGateway` is startup project

> The app runs EF migrations automatically at startup (`Database.Migrate()`), so DB credentials must permit schema updates.

## 3.1) First-run setup wizard and `ConfigComplete`

On first start, the gateway validates its settings and the database connection. If anything is missing it starts a temporary setup wizard at `/setup` (every other path redirects there). The wizard is anonymous, so run first-time setup on a private network or behind a firewall until it is finished.

1. Start the app and browse to `/setup`.
2. Complete each step (database, Entra, certificates, gateway URLs). Values are saved as you go.
3. When every step validates, the wizard writes `"ConfigComplete": true` to the **data-folder** `appsettings.json`, shows the Complete page, and the gateway starts in the same process (no restart needed).

**Data folder** (where the wizard writes its `appsettings.json`):
- `HQ_MCPGATEWAY_DATA_PATH` environment variable, if set
- Linux: `/var/lib/HQ.MCPGateway`
- Windows: the common application-data folder (for example `C:\ProgramData\HQ.MCPGateway`), falling back to the per-user folder

The process needs read/write access to this folder. If the flag cannot be written, the wizard shows an error and does not finish.

**Once `ConfigComplete` is `true`:**
- `/setup` returns 404, even if the database is down or settings are invalid.
- Startup skips the wizard and the database check. If the database is unavailable the gateway starts degraded or fails on its own; it never re-opens the wizard.

**To re-run the wizard** (for example to change the database), stop the app and set `"ConfigComplete": false` (or delete the line) in the data-folder `appsettings.json`, then start it again. The flag can also be set by any other configuration source, such as an environment variable `ConfigComplete=true`.

**Containers:** mount the data folder as a persistent volume, or the flag is lost on restart and the wizard re-opens.

### 3.2) Trusted proxies (required behind a load balancer or reverse proxy)

The gateway ignores `X-Forwarded-For` / `X-Forwarded-Proto` unless the request comes from a trusted proxy. Rate limits use the real client address, so without this every user appears to come from the proxy. Set, in `appsettings.json`, the data-folder `appsettings.json` or environment variables:

```json
"ForwardedHeaders": {
  "KnownProxies": [ "10.0.0.5" ],
  "KnownNetworks": [ "10.0.1.0/24" ],
  "ForwardLimit": 1
}
```

An invalid IP or CIDR entry stops startup with an error naming the entry. With no proxies listed, forwarded headers are ignored and the direct connection address is used.

---

## 4) SQL Server database setup

## 4.1 Connection string
Set `ConnectionStrings:Gateway` in `HQ.MCPGateway/appsettings.json` (or user-secrets/env vars). This is the only setting that remains in `appsettings.json`, because it is required before the database can be opened.

Example format:

```json
"ConnectionStrings": {
  "Gateway": "Server=YOURSERVER;Database=HQMCPGateway;User Id=...;Password=...;Encrypt=True;TrustServerCertificate=True;"
}
```

## 4.2 Migrations
- Migrations are included in `HQ.MCPGateway/Migrations`.
- Startup calls `db.Database.Migrate()`, so latest schema is applied automatically.

If you prefer manual migration application in CI/CD, run migrations there and deploy app with lower DB rights.

## 4.3 Application settings table
- All settings other than the connection string are stored in `dbo.AppSettings` (`Key` nvarchar(450) primary key, `Value` nvarchar(max)).
- The table is created by the `AddAppSettings` migration and, if missing, by the settings loader. Setup works when the table is empty.
- Keys are flattened with colons (for example `OAuth:AllowedRedirectOrigins:0`).
- Certificates and their passwords are stored in this table (see section 5).

---

## 5) Certificates and cryptography setup

This app uses multiple certificate contexts:

1. **OpenIddict signing certificate** (`OAuth:SigningCertificateData` + `OAuth:SigningCertificatePassword`)
2. **OpenIddict encryption certificate** (`OAuth:EncryptionCertificateData` + `OAuth:EncryptionCertificatePassword`)
3. **Data Protection key encryption certificate** (uses the OAuth encryption certificate data)
4. **Optional AzureAd client certificate** for app credentials (`AzureAd:ClientCertificateData` + `AzureAd:ClientCertificatePassword`)

Certificates are stored in the database as base64-encoded PFX data in `dbo.AppSettings`. Windows certificate stores are not used, and the gateway does not need the `.pfx` files at runtime once they are saved.

## 5.1 OpenIddict signing/encryption certificates (required)
Configure in the `OAuth` section:

- `SigningCertificateData` / `SigningCertificatePassword`
- `EncryptionCertificateData` / `EncryptionCertificatePassword`

Each certificate must include its private key, and the password must match.

In the setup wizard, select an existing `.pfx` file or create a new self-signed one. The file's bytes and password are saved to the database when the step is saved. The `*CertificateFile` fields are kept only as display/input references.

> Startup validation reports missing data, wrong passwords, and certificates without private keys before the gateway starts.

## 5.2 Data Protection key-ring (required)
The app persists Data Protection keys to:
- `DataProtection:KeyRingPath`, if provided
- else fallback `%ProgramData%/HQ.MCPGateway/DataProtection-Keys`

The key ring is encrypted with the certificate stored in `OAuth:EncryptionCertificateData`.

Ensure:
- directory exists (app creates if missing)
- app identity has read/write ACLs

## 5.3 Optional AzureAd certificate auth mode
For Entra app credentials, startup supports:
- **preferred**: client certificate stored in `AzureAd:ClientCertificateData`
- **fallback**: `AzureAd:ClientSecret`

Set in the `AzureAd` section:
- `ClientCertificateData` (base64 PFX, saved by the setup wizard)
- `ClientCertificatePassword` (if needed)

Startup logs chosen mode:
- `ClientCertificate` (database-stored)
- or `ClientSecret` (fallback)

---

## 6) Microsoft Entra setup

This app uses Entra for interactive sign-in and delegated token acquisition.

## 6.1 Create app registration (Web)
Create an Entra app for HQ.MCPGateway web sign-in.

Configure:
- Redirect URI (web): `https://YOUR-GATEWAY/signin-oidc`
- Front-channel logout optional

Copy values into `AzureAd`:
- `Instance`
- `TenantId`
- `ClientId`
- `CallbackPath` (`/signin-oidc`)

## 6.2 Client credential for Microsoft.Identity.Web
Choose one:

### Option A (secret)
- Create client secret in Entra
- set `AzureAd:ClientSecret`

### Option B (certificate)
- upload cert public key to app registration
- import the `.pfx` through the setup wizard (stored in the database as `AzureAd:ClientCertificateData`)
- optionally set `AzureAd:ClientCertificatePassword`

## 6.3 Delegated permissions required
Grant delegated permissions for the web app to call downstream APIs used by gateway services:

- Microsoft Graph delegated scope for user search/list:
  - `User.ReadBasic.All` (or your configured equivalent)
  - set `AzureAd:GraphUserReadScope`

- Downstream MCP delegated scope (configured under `DownstreamApis:GitHubMcp:Scopes[0]`)
  - must exist on downstream app
  - users/admin must consent per your tenant policy

Admin-consent if tenant policy requires it.

---

## 7) App configuration reference

> Only `ConnectionStrings:Gateway` lives in `appsettings.json`. The sections below are stored in `dbo.AppSettings` (flattened keys) and are normally entered through the setup wizard.

## 7.1 `AzureAd`
```json
"AzureAd": {
  "Instance": "https://login.microsoftonline.com/",
  "TenantId": "...",
  "ClientId": "...",
  "CallbackPath": "/signin-oidc",
  "Audience": "api://...",
  "ClientSecret": "...",
  "ClientCertificateData": "<base64 PFX, stored in dbo.AppSettings>",
  "ClientCertificatePassword": "",
  "GraphUserReadScope": "https://graph.microsoft.com/User.ReadBasic.All"
}
```

## 7.2 `OAuth`
```json
"OAuth": {
  "EnableDynamicRegistration": true,
  "AllowedRedirectOrigins": [ "https://client.example.com" ],
  "ApprovedClientIds": [],
  "DynamicRegistrationRetentionDays": 30,
  "DynamicRegistrationCleanupIntervalMinutes": 60,
  "SigningCertificateData": "<base64 PFX, stored in dbo.AppSettings>",
  "SigningCertificatePassword": "...",
  "EncryptionCertificateData": "<base64 PFX, stored in dbo.AppSettings>",
  "EncryptionCertificatePassword": "..."
}
```

## 7.3 `Gateway`
```json
"Gateway": {
  "BaseUrl": "https://YOUR-GATEWAY/",
  "McpResource": "https://YOUR-GATEWAY/mcp",
  "OAuthRegistrationEndpoint": "https://YOUR-GATEWAY/oauth/register"
}
```

## 7.4 `DownstreamApis`
```json
"DownstreamApis": {
  "GitHubMcp": {
	"BaseUrl": "https://downstream.example/mcp",
	"Scopes": [ "api://downstream-app-id/MCP.Access" ]
  }
}
```

## 7.5 `DataProtection`
```json
"DataProtection": {
  "KeyRingPath": "D:\\Shared\\HQ.MCPGateway\\DataProtectionKeys"
}
```

---

## 8) Start the app and smoke-test

1. Run app with HTTPS profile.
2. Confirm startup logs include:
   - AzureAd auth mode selected (`ClientSecret` or `ClientCertificate`)
3. Browse to root `/`:
   - you should see home page with project name and welcome text.
4. Sign in.
5. Verify taskbar navigation appears and theme picker works.

---

## 9) Register a downstream MCP server (admin UI)

Navigate to **MCP Servers**.

Create server record with:
- Name
- Endpoint (`https://.../mcp`) — HTTPS required
- Authentication mode
- Token endpoint/client/scope/secret ref as needed

Supported auth modes include:
- None
- API key (`X-` header only)
- Bearer token
- OAuth client credentials
- Entra OBO

Security validations in place:
- endpoint and token endpoint must be HTTPS
- secret name must match `MCPGATEWAY_SECRET_*`

---

## 10) Discover tools from a server

From MCP Servers page, use **Discover tools** action.

This calls downstream `tools/list` and stores/updates tools for that server.

If a previously missing tool reappears, it is re-enabled automatically.

---

## 10.1) Downstream sign-in page (Connections)

Signed-in users can open **Connections** (`/Connections`) to see every enabled MCP server with its website URL.

- Servers using **Entra OBO** with a scope show a **Re-authenticate** button. It starts a Microsoft sign-in (with account selection) for that server's scope and returns to the page. Use it when a tool call reports that sign-in is required.
- Servers using API key, bearer token or client credentials show "Managed by the gateway" and have no button; those credentials are held by the gateway.
- The page is open to every signed-in user and shows server URLs. To limit it to admins, change the `[Authorize]` on `ConnectionsController` to the `GatewayAdmin` policy.
- The delegated scope must be consented in Entra (section 6.3).

---

## 11) Grant tools to users (Tool Grants page)

Workflow now is principal-first:

1. Open **Tool Grants**.
2. Search/select a principal.
3. Table appears with all available tools and **Allowed** checkboxes.
4. Use **Select all** / **Unselect all** as needed.
5. Click **Save changes**.

This writes per-user grant rows (`ToolGrant`) for available tools.

---

## 12) Consent management

For explicit-consent OAuth clients:
- user sees consent screen when grant missing/expired
- grants persisted in DB
- users can manage grants at:
  - **My Consents** (`/oauth/consents`)
  - revoke via UI or API

---

## 13) Dynamic OAuth client registration

Endpoint: `POST /oauth/register`

Requirements:
- `OAuth:EnableDynamicRegistration = true`
- registration is anonymous when enabled; restrict network exposure if public enrollment is unwanted
- redirect URI origins must match `OAuth:AllowedRedirectOrigins`
- if `OAuth:ApprovedClientIds` is configured, requests must include an approved `client_id`
- endpoint is rate-limited

Stale never-used dynamic clients are cleaned by background service.

---

## 14) Operational checks

## 15.1 Common startup failures

### `DataProtection:... certificate not found`
- Ensure encryption certificate file and password are correct
- Ensure cert exists in store and app identity can read private key

### `Invalid column name ...`
- Migration not applied to environment DB
- verify startup `Database.Migrate()` succeeds
- check `__EFMigrationsHistory`

## 15.2 Graph lookup issues (Tool Grants principal search)
- token acquisition logs from Microsoft.Identity.Web
- request cancellations now handled gracefully in directory service

## 15.3 OAuth registration denied
- verify `EnableDynamicRegistration`
- verify `ApprovedClientIds` is empty or matches the requested `client_id`
- verify redirect origin allowlist

---

## 16) Security decisions currently in effect

- Outbound host allowlist is accepted by design (not enforced in code currently).
- `/mcp` is intentionally excluded from app rate limiting policy.

If policy changes, implement these at config + runtime enforcement points.

---

## 17) Recommended deployment sequence

1. Provision certificates and key-ring path ACLs.
2. Configure appsettings (or secure equivalents).
3. Validate Entra registration and delegated scopes.
4. Deploy app.
5. Confirm startup logs and migration success.
6. Sign in and verify admin UX.
7. Register at least one server and discover tools.
8. Grant tool access to pilot users.
9. Validate MCP client end-to-end with OAuth authorize/token flow.

---

## 18) Quick checklist

- [ ] SQL connection string valid
- [ ] Setup wizard completed and `ConfigComplete` is `true` in the data-folder `appsettings.json`
- [ ] Data folder writable and persisted (volume in containers)
- [ ] `ForwardedHeaders` proxies configured if behind a proxy
- [ ] OpenIddict signing cert available
- [ ] OpenIddict encryption cert available
- [ ] Data Protection key path writable
- [ ] Entra web app registration configured
- [ ] Client secret or certificate mode configured
- [ ] Graph scope configured and consented
- [ ] Downstream delegated scope configured and consented
- [ ] Dynamic registration enabled and redirect origins allowed (if using `/oauth/register`)
- [ ] At least one MCP server registered
- [ ] Tools discovered
- [ ] Grants assigned to target users
