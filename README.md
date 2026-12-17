# HQ.MCPGateway

ASP.NET Core 10 MVC gateway that acts as both an MCP server and outbound MCP client.

<p align="center">
  <img src="https://raw.githubusercontent.com/FairfieldTekLLC/MCPGateway/main/Pictures/DashBoard.png" alt="MCP Gateway Dashboard" width="800">
</p>

## Current status

This README reflects the current implementation in the repository, including recent security, OAuth, and UX updates.

## Implemented

### MCP server and dispatch
- Inbound JSON-RPC MCP endpoint at `POST /mcp`.
- Supported MCP methods: `initialize`, `ping`, `tools/list`, `tools/call`.
- Advertised gateway tools:
  - `search_tools`
  - `get_tool_schema`
  - `execute_tool`
- Explicit audience/scope enforcement on `/mcp`:
  - OpenIddict validation audience set to `Gateway:McpResource`.
  - Authorization policy requires `mcp` scope claim.

### Outbound MCP client behavior
- Outbound `tools/list` and `tools/call` over HTTP.
- Response parsing supports JSON and SSE envelopes.
- `HttpCompletionOption.ResponseHeadersRead` used to avoid full buffering before bounded parsing.
- Bounded response reading with size caps.
- Short-lived session reuse/pooling per server+user with retry on stale pooled session.
- Downstream session cleanup (`DELETE`) retained for expired/closed sessions.

### Authentication and authorization
- Entra cookie sign-in for MVC.
- OpenIddict server for OAuth authorize/token endpoints.
- Admin policy (`GatewayAdmin`) backed by DB role + active flag behavior.
- First-user auto-admin bootstrap removed (explicit admin assignment only).

### OAuth consent and grant management
- Explicit consent UI implemented (`Views/OAuth/Consent.cshtml`).
- Consent grants stored in `OAuthConsentGrants` with unique `(Subject, ClientId, Scope)`.
- Consent deny path routed through authorize endpoint (`consent_denied=1`) for proper OAuth error handling.
- Consent grant expiry policy applied (`ConsentGrantLifetime`).
- Manual consent management:
  - `GET /oauth/consents` (list)
  - `POST /oauth/consents/revoke` (UI revoke)
  - `DELETE /oauth/consents/{id}` (API revoke)

### Dynamic registration
- Dynamic registration can be enabled/disabled via config.
- When enabled, `/oauth/register` accepts anonymous registration without a shared key. Restrict its network exposure if public registration is not desired.
- Redirect URI origins must appear in `OAuth:AllowedRedirectOrigins`; `OAuth:ApprovedClientIds`, if set, may also reject requests without an approved `client_id`.
- Rate-limited registration policy (`OAuthRegistration`).
- Dynamic clients tagged in OpenIddict application properties.
- Background cleanup service removes stale, never-used dynamic registrations.
- Dynamic clients are granted the `authorization_code` and `refresh_token` grants, the `mcp` and `offline_access` scopes, and PKCE is required.

### Supported MCP clients
- **Open WebUI**
- **Rakazo**

Both connect through OAuth 2.0 authorization code flow with PKCE using dynamic client registration:
- Add each client's HTTPS callback origin (for example `https://rakazo.bfsaul.net`) to `OAuth:AllowedRedirectOrigins`, one origin per line on the Configuration page.
- Unauthenticated `/mcp` requests return `401` with a `WWW-Authenticate: Bearer resource_metadata="..."` header that points to `/.well-known/oauth-protected-resource/mcp`, so clients can discover the authorization server.
- Clients may request the `mcp` and `offline_access` scopes. `offline_access` enables refresh tokens.

### Rate limiting
- Policy-based rate limiting enabled.
- Applied to:
  - `/oauth/register`
  - `/oauth/authorize`
  - `/oauth/token`
- `/mcp` intentionally excluded by design.


### Data protection and key durability
- Data Protection key-ring persisted to filesystem path:
  - `DataProtection:KeyRingPath`, or fallback `%ProgramData%/HQ.MCPGateway/DataProtection-Keys`.
- Key-ring protected with the OAuth encryption certificate (`OAuth:EncryptionCertificateData`, password in `OAuth:EncryptionCertificatePassword`), loaded from the database.

### Azure AD app credential mode (secret or certificate)
- Startup selects Azure AD app auth mode:
  - certificate (`AzureAd:ClientCertificateData`, base64 PFX stored in the database, optional `AzureAd:ClientCertificatePassword`), preferred when present
  - client secret fallback (`AzureAd:ClientSecret`)
- Startup log line reports selected mode for operations troubleshooting.

### Outbound endpoint and secret hardening
- Server endpoint and token endpoint must be HTTPS.
- Redirect-follow disabled on outbound `mcp` and `oauth` clients.
- Credential secret names restricted to `MCPGATEWAY_SECRET_*` pattern.
- Server create/edit switched from direct entity binding to dedicated view model.

### UI/UX updates
- Default route now points to `Home/Index` (welcome page).
- Shared navigation redesigned to taskbar style and made sticky.
- Light/Dark theme selector in header.
- Theme preference persisted per user in DB (`SecurityUsers.PreferredTheme`) and applied at render.
- Immediate theme visual switch before postback via JavaScript.
- Tool Grants page redesigned:
  - principal-first search workflow
  - grants table shown only after account selection
  - per-tool allowed checkbox list
  - select all / unselect all / save flow
  - internal scroll area with viewport-aware resizing.

## Configuration keys

Only `ConnectionStrings:Gateway` is stored in `appsettings.json`. All other keys are stored in the `dbo.AppSettings` table (flattened colon-delimited keys with string values, e.g. `OAuth:AllowedRedirectOrigins:0`) and are managed through the setup wizard. Certificates are stored as base64 PFX data in `*CertificateData` keys, with passwords in `*CertificatePassword` keys.

### `AzureAd`
- `AzureAd:Instance`
- `AzureAd:TenantId`
- `AzureAd:ClientId`
- `AzureAd:CallbackPath`
- `AzureAd:Audience`
- `AzureAd:ClientSecret` (fallback mode)
- `AzureAd:ClientCertificateData` (base64 PFX, preferred mode when present)
- `AzureAd:ClientCertificatePassword` (optional)
- `AzureAd:GraphUserReadScope`

### `OAuth`
- `OAuth:EnableDynamicRegistration`
- `OAuth:AllowedRedirectOrigins` (`https` origins)
- `OAuth:ApprovedClientIds`
- `OAuth:DynamicRegistrationRetentionDays`
- `OAuth:DynamicRegistrationCleanupIntervalMinutes`
- `OAuth:MaxDynamicRegistrations` (default 1000; new registrations are refused with 503 once reached)
- `OAuth:SigningCertificateData` / `OAuth:SigningCertificatePassword` (base64 PFX stored in database)
- `OAuth:EncryptionCertificateData` / `OAuth:EncryptionCertificatePassword` (base64 PFX stored in database)

### `Gateway`
- `Gateway:BaseUrl`
- `Gateway:McpResource`
- `Gateway:OAuthRegistrationEndpoint`

### `DataProtection`
- `DataProtection:KeyRingPath` (optional; fallback path used if omitted)

### `DownstreamApis`
- `DownstreamApis:GitHubMcp:BaseUrl`
- `DownstreamApis:GitHubMcp:Scopes`

## Notes and accepted design decisions

- Outbound host allowlist is **accepted risk / by design** for this deployment model.
- `/mcp` is intentionally excluded from rate limiting by current policy decision.

## Development setup

1. Install .NET 10 SDK and SQL Server.
2. Configure `appsettings.json` (or environment/secret providers) with `ConnectionStrings:Gateway` only.
3. Run the application. Startup applies EF migrations (`Database.Migrate()`), creates `dbo.AppSettings` if needed, and loads the remaining settings from the database.
4. Complete the setup wizard. It saves AzureAd/OAuth settings, certificates (imported from `.pfx` files or self-signed and stored as base64), and passwords to `dbo.AppSettings`.

## Important operational reminder

- Hand-authored migration/snapshot changes should be validated carefully in each environment before deployment.
