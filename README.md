# HQ.MCPGateway

ASP.NET Core 10 MVC gateway that acts as both an MCP server and outbound MCP client.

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

### Rate limiting
- Policy-based rate limiting enabled.
- Applied to:
  - `/oauth/register`
  - `/oauth/authorize`
  - `/oauth/token`
- `/mcp` intentionally excluded by design.

### Upstream OAuth (user-scoped)
- Upstream authorization-code + PKCE flow with per-user token storage.
- Replay-protected state nonce and cleanup job.
- Refresh path includes:
  - in-process locking
  - cross-instance SQL app lock (`sp_getapplock`)
  - rowversion/concurrency handling.
- Connect flow is cookie-authenticated user flow (not admin-only), aligned with user token ownership.

### Data protection and key durability
- Data Protection key-ring persisted to filesystem path:
  - `DataProtection:KeyRingPath`, or fallback `%ProgramData%/HQ.MCPGateway/DataProtection-Keys`.
- Key-ring protected with certificate (`OAuth:EncryptionCertificateThumbprint`).

### Azure AD app credential mode (secret or certificate)
- Startup selects Azure AD app auth mode:
  - certificate (`AzureAd:ClientCertificateFile`, optional password), preferred when file exists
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

### `AzureAd`
- `AzureAd:Instance`
- `AzureAd:TenantId`
- `AzureAd:ClientId`
- `AzureAd:CallbackPath`
- `AzureAd:Audience`
- `AzureAd:ClientSecret` (fallback mode)
- `AzureAd:ClientCertificateFile` (preferred mode when file exists)
- `AzureAd:ClientCertificatePassword` (optional)
- `AzureAd:GraphUserReadScope`

### `OAuth`
- `OAuth:EnableDynamicRegistration`
- `OAuth:AllowedRedirectOrigins` (`https` origins)
- `OAuth:ApprovedClientIds`
- `OAuth:DynamicRegistrationRetentionDays`
- `OAuth:DynamicRegistrationCleanupIntervalMinutes`
- `OAuth:SigningCertificateThumbprint`
- `OAuth:EncryptionCertificateThumbprint`

### `Gateway`
- `Gateway:BaseUrl`
- `Gateway:McpResource`
- `Gateway:OAuthRegistrationEndpoint`
- `Gateway:UpstreamOAuthIssuer`
- `Gateway:UpstreamOAuthCallbackUrl`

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
2. Configure `appsettings.json` (or environment/secret providers) for:
   - connection strings
   - AzureAd settings
   - OAuth certificate thumbprints
3. Ensure required certificates are available (OpenIddict signing/encryption and Data Protection key protection).
4. Run application; startup applies EF migrations (`Database.Migrate()`).

## Important operational reminder

- Hand-authored migration/snapshot changes should be validated carefully in each environment before deployment.
