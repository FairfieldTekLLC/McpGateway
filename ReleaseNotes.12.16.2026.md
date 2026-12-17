# Release Notes - 12.16.2026

Focus: making HQ.MCPGateway work with OAuth MCP clients (Open WebUI and Rakazo), plus diagnostics for OAuth and tool-call failures.

## Added

- **OAuth discovery challenge on `/mcp`.** Unauthenticated or rejected `/mcp` requests that return `401` now include `resource_metadata` in the `WWW-Authenticate` header:
  `WWW-Authenticate: Bearer resource_metadata="{BaseUrl}/.well-known/oauth-protected-resource/mcp"`
  - Implemented as inline middleware in `Program.cs`, registered after `UseExceptionHandler()` and before `UseStatusCodePages()`.
  - If an authentication handler already wrote a `Bearer ...` header, `resource_metadata` is appended to it. If `resource_metadata` is already present, the header is left alone.
  - Lets MCP clients discover the authorization server and start the OAuth flow.
- **OpenIddict rejection logging** (`Services/OpenIddictRejectionLogger.cs`). Every rejection is logged as one structured warning:
  - Authorization endpoint errors.
  - Token endpoint errors.
  - MCP access-token validation challenges (for example `missing_token`), logged with `Endpoint=mcp-access-token`.
  - Fields: `Endpoint`, `Error`, `Description`, `ErrorUri`, `ClientId`, `RedirectUri`, `Scope`.
  - Tokens, codes, PKCE verifiers, secrets, headers and bodies are never logged. Control characters are stripped and values are capped at 512 characters.
  - Registered in `GatewayServiceCollectionExtensions.cs` for the server and validation pipelines.
- **Dynamic registration redirect URI diagnostics** (`OAuthRegistrationController`). Each `invalid_redirect_uri` rejection now writes a structured warning with only the redirect URI and a reason. The client response is unchanged. Reasons:
  - `redirect_uris_missing_or_not_array`
  - `redirect_uri_not_string`
  - `not_absolute_uri`
  - `scheme_not_https`
  - `contains_fragment`
  - `contains_user_info`
  - `origin_not_allowed`
  - `no_redirect_uris`
  - `too_many_redirect_uris`
  - `duplicate_redirect_uris`
- **Stack traces in audit rows.** Failed tool calls and gateway-level errors now record a truncated stack trace in `Audits.ContextJson`.
  - Downstream tool-call failures (`GatewayService`): `message` (500 characters), `innerMessage` (500 characters) and `stackTrace` (4000 characters).
  - Gateway-level errors (`GatewayErrorAuditor`): `stackTrace` (4000 characters) added next to the existing method and message.
  - No schema change (`ContextJson` is `nvarchar(max)`).
- **README: Supported MCP clients.** Lists Open WebUI and Rakazo, how they connect, and the allowlist setup step.

## Changed

- **Dynamic client permissions.** Clients registered through `/oauth/register` now also receive:
  - the `refresh_token` grant type,
  - the `scp:offline_access` scope permission.
  - The registration response now lists `refresh_token` in `grant_types`.
  - Existing permissions are unchanged: the authorization and token endpoints, `authorization_code`, `code`, the `mcp` scope, the MCP resource, and the PKCE requirement.
- **Authorize scope check.** `OAuthController.Authorize` previously rejected any scope other than `mcp`. It now allows `mcp` and `offline_access`. The `mcp` scope is still required. This enables refresh tokens.
- **Configuration page: allowed redirect origins.** `OAuth:AllowedRedirectOrigins:0` is shown as one multi-line text box with one origin per line.
  - The indexed rows (`:0`, `:1`, ...) are merged for display and split back into indexed rows on save.
  - Input is split on CR, LF, spaces and tabs. Blank lines and duplicate origins are dropped.
  - Stale higher-index rows are deleted.
  - Deleting the row removes all origins.
  - Changes: `ConfigurationController.cs`, `Views/Configuration/Index.cshtml`.

## Fixed

- **`invalid_scope` for `offline_access`.** Clients that requested `mcp offline_access` were rejected with "An unsupported OAuth scope was requested." The authorize action now accepts that scope set.
- **OpenIddict ID2065 (client not allowed to use `offline_access`).** Dynamically registered clients lacked the `offline_access` scope permission and the refresh-token grant. They are now granted both.
- **Clients could not discover OAuth.** `/mcp` returned `401` with no pointer to the protected-resource metadata. The new `WWW-Authenticate` header provides it.
- **Allowed redirect origins entered as one line.** Origins stored as a single space-separated value were not parsed into separate entries. The configuration page now writes one indexed row per origin.

## Upgrade notes

- **Existing dynamic clients are not updated.** Clients registered before this release (including the earlier Rakazo registration) lack the new permissions. Have the client remove the connection and register again, or delete the old dynamic client rows.
- **Consent prompt.** Consent grants are keyed on the exact scope string. Users who consented to `mcp` alone will be asked again when a client requests `mcp offline_access`.
- **Client configuration.** In the MCP client, set authentication to OAuth (for example OAuth 2.1 with dynamic client registration), not "No authentication". With no authentication the client sends no token, and `/mcp` returns `401` with `Error=missing_token`.
- **Origin allowlist.** Add each client's HTTPS origin (for example `https://openwebui.bfsaul.net` and `https://rakazo.bfsaul.net`) to `OAuth:AllowedRedirectOrigins`, one per line. A restart is needed for the setting to take effect.
- **Stack traces in audit data.** Audit `ContextJson` can now contain stack traces. If any tool or API returns `ContextJson` to MCP clients (for example `get_log_entry`), review what is exposed.

## Known Issues

- **Not verified end to end.** The `WWW-Authenticate` header, the refresh-token flow and the Rakazo registration were not confirmed against a running gateway in this session. Check them after deploying.
- **Registration returned `403` in one diagnostic test.** `/oauth/register` returned `403 Forbidden` for an anonymous test request. The cause (`OAuth:EnableDynamicRegistration` disabled, `OAuth:ApprovedClientIds` blocking a request with no `client_id`, or a device in front of the app) was not determined. Access-denied registration rejections are not logged yet.
- **Authentication and OAuth rejections are only in the application log.** They are not written to the `Audits` table.
- **In-band tool errors** (`isError: true`) still do not record the downstream error text or a stack trace.
