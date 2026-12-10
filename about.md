# About HQ.MCPGateway

**Author: Vincent Gee**

HQ.MCPGateway is an ASP.NET Core 10 gateway that presents a single, access-controlled Model Context Protocol (MCP) endpoint to clients while connecting to multiple upstream MCP servers. It combines an MVC administration interface, an OAuth authorization server, an MCP server, and an outbound MCP client. Administrators register upstream servers and discover their tools; users can search, inspect, and execute only tools granted to their identity.

## At a glance

- **One gateway for many servers:** aggregate registered upstream MCP tools behind `POST /mcp`.
- **Discover before executing:** expose three gateway tools—`search_tools`, `get_tool_schema`, and `execute_tool`—rather than publishing every upstream tool directly as a separate gateway tool.
- **Per-user access control:** server and tool availability is filtered by enabled state, active users, and explicit tool grants.
- **Identity-aware connections:** use Microsoft Entra ID for the administration UI and delegated upstream access, and OpenIddict for MCP client OAuth tokens.
- **Accountability:** persist execution audits and support idempotency keys to avoid repeating a previously completed tool call.
- **Operations UI:** configure servers, manage users and grants, and monitor activity in a dashboard.

## How it works

1. An administrator adds an upstream MCP server, selects its authentication method, and refreshes its tool catalog. The gateway stores tool descriptions and input schemas in SQL Server; tools no longer reported by a server are disabled rather than deleting their grants.
2. An administrator assigns per-tool grants to a user. An active user authenticates a client through the gateway's OAuth flow.
3. The client calls `POST /mcp` with a gateway-issued bearer token. The gateway validates its audience and `mcp` scope, identifies the user, and handles MCP JSON-RPC requests.
4. The client uses `search_tools` to find authorized tools (with pagination), `get_tool_schema` to inspect arguments, and `execute_tool` with a tool ID and arguments to run a tool.
5. For execution, the gateway checks the grant, writes an audit intent, obtains the upstream credential appropriate to that server, initializes or reuses an upstream MCP session, sends `tools/call`, and records the outcome.

The gateway supports MCP `initialize`, `ping`, `tools/list`, and `tools/call` on its inbound endpoint. Its outbound client handles upstream JSON and server-sent-event response envelopes, bounded response reads, session reuse, stale-session handling, and cleanup of expired sessions.

## Features

### Server and tool administration

The MVC interface lets administrators create, edit, enable, and remove upstream server registrations and refresh their tool catalogs. Each server can have its own URL, scope, and authentication configuration. Registered tools retain their names, descriptions, input schemas, and enabled status. Tools are searched by name, server, and description; search results expose pagination metadata including `total` and `hasMore`.

### Security and access management

- Microsoft Entra ID cookie sign-in protects the administration interface. Gateway administrators are explicitly assigned through database-backed user roles and active status; there is no first-user auto-admin bootstrap.
- The MCP endpoint requires an OpenIddict-validated access token with the configured resource audience and `mcp` scope. Per-user, per-tool grants constrain search, schema retrieval, and execution.
- OAuth authorization-code flow supports interactive consent, stored consent grants, expiry, user-managed listing, and revocation. Dynamic client registration at `/oauth/register` is optional and rate-limited; when enabled, it accepts anonymous requests without a shared key and validates redirect origins.
- Outbound server authentication modes include no authentication, API key, bearer token, OAuth client credentials, per-user OAuth authorization code with PKCE, and delegated Entra access. Gateway-issued MCP principals and Entra cookie principals use their respective token-acquisition paths.
- Upstream OAuth authorization uses user-scoped tokens and replay-protected state. Its refresh flow includes concurrency controls; Entra token acquisition uses a distributed SQL Server token cache.
- HTTPS is required for configured upstream and token endpoints. Outbound MCP/OAuth HTTP clients do not follow redirects, and credential names are restricted to the configured environment-secret naming pattern.

### Audit and reliability

Tool execution writes an intent audit before calling an upstream server and updates the record with success or failure. An optional idempotency key can replay a stored successful result rather than repeat a side effect; concurrent duplicates are controlled by database constraints. Correlation IDs and structured logs help trace requests. Background services sweep expired MCP sessions and stale OAuth state and registration records.

### Dashboard and user experience

The administration dashboard reports connection activity, calls, policy violations, blocked tools, recent activity, and usage trends. It provides an API for dashboard data and uses SignalR to broadcast updates. Administrators can manage servers, security users, and tool grants in Razor views. Users can select a light or dark theme, saved to their profile.

### Health and deployment

The application exposes `/health/live` and `/health/ready` (the latter checks database readiness). It stores gateway data with EF Core and SQL Server and can apply migrations at startup under a SQL application lock, or leave migrations to the deployment process. Data Protection keys are persisted to a configurable filesystem location and protected by a configured certificate. Entra application credentials can use a certificate when available or a client secret fallback.

## Technology

.NET 10, ASP.NET Core MVC/Razor Views, MCP JSON-RPC, Microsoft.Identity.Web/MSAL, OpenIddict, Entity Framework Core with SQL Server, SignalR, and xUnit integration tests.

## Getting started

See [README.md](README.md) for implemented endpoints, configuration keys, and development setup, and [setup.md](setup.md) for additional setup guidance. A deployment needs a SQL Server database, configured Entra and OAuth applications, signing/encryption and Data Protection certificates, and access to its upstream MCP servers. Keep client secrets, certificates, and connection strings out of source control.

> **Scope:** This describes the `HQ.MCPGateway` project, not the individual upstream MCP servers or their own tools. Supported upstream capabilities depend on each registered server and the user's grants.
