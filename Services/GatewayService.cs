using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

public sealed class GatewayService(GatewayDb db, McpClient client)
{
    public async Task<int> RefreshAsync(int serverId, CancellationToken ct, ClaimsPrincipal? user = null)
    {
        var server = await db.Servers.Include(s => s.Tools).SingleAsync(s => s.Id == serverId && s.Enabled, ct);
        var result = await client.CallAsync(server, McpMethodNames.ToolsList, new { }, ct, user);
        var tools = result.GetProperty("tools").EnumerateArray();
        var seen = new HashSet<string>();
        foreach (var item in tools)
        {
            var name = item.GetProperty("name").GetString()!;
            seen.Add(name);
            var tool = server.Tools.SingleOrDefault(t => t.Name == name);
            if (tool == null)
            {
                tool = new McpTool { Name = name };
                server.Tools.Add(tool);
            }

            tool.Description = item.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
            tool.InputSchemaJson = item.TryGetProperty("inputSchema", out var schema) ? schema.GetRawText() : "{}";
            tool.Enabled = true;
        }

        // Do not delete grants for temporarily missing tools.
        foreach (var tool in server.Tools.Where(t => !seen.Contains(t.Name))) tool.Enabled = false;
        await db.SaveChangesAsync(ct);
        return seen.Count;
    }

    public async Task<object> SearchAsync(string principal, string query, int offset, int limit, CancellationToken ct)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8)
            .ToArray();
        var tools = await Allowed(principal).Include(t => t.Server).Take(1000).ToListAsync(ct);
        // A word found in the tool name counts more than one found only in the server name or description.
        var scored = tools.Select(t => new
        {
            t.Id, tool = $"{t.Server.Name}.{t.Name}", t.Description,
            score = terms.Sum(w =>
                (t.Name.Contains(w, StringComparison.OrdinalIgnoreCase) ? 3 : 0) +
                ((t.Server.Name + " " + t.Description).Contains(w, StringComparison.OrdinalIgnoreCase) ? 1 : 0))
        }).ToList();
        var matches = scored.Where(t => t.score > 0).OrderByDescending(t => t.score)
            .ThenBy(t => t.tool, StringComparer.OrdinalIgnoreCase).ToList();
        // Empty query or no keyword hit: list what the caller is allowed to use instead of nothing.
        if (matches.Count == 0) matches = scored.OrderBy(t => t.tool, StringComparer.OrdinalIgnoreCase).ToList();
        offset = Math.Max(0, offset);
        limit = limit <= 0 ? 100 : Math.Min(limit, 200);
        var page = matches.Skip(offset).Take(limit).Select(t => new { t.Id, t.tool, t.Description }).ToList();
        return new
        {
            total = matches.Count, offset, returned = page.Count, hasMore = offset + page.Count < matches.Count,
            tools = page
        };
    }

    public async Task<object> SchemaAsync(string principal, int toolId, CancellationToken ct)
    {
        var t = await Allowed(principal).Include(x => x.Server).SingleAsync(x => x.Id == toolId, ct);
        return new
        {
            t.Id, server = t.Server.Name, t.Name, t.Description,
            inputSchema = JsonDocument.Parse(t.InputSchemaJson).RootElement.Clone()
        };
    }

    public async Task<JsonElement> ExecuteAsync(string principal, int toolId, JsonElement args, CancellationToken ct,
        ClaimsPrincipal? user = null, string? idempotencyKey = null)
    {
        var t = await Allowed(principal).Include(x => x.Server).SingleAsync(x => x.Id == toolId, ct);

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            // A prior successful execution with the same key is replayed instead of re-running the side effect.
            var prior = await db.Audits
                .AsNoTracking()
                .Where(a => a.PrincipalObjectId == principal && a.ToolId == toolId
                            && a.IdempotencyKey == idempotencyKey && a.Success && a.ResultJson != null)
                .OrderByDescending(a => a.Id)
                .FirstOrDefaultAsync(ct);

            if (prior is not null)
                return JsonDocument.Parse(prior.ResultJson!).RootElement.Clone();
        }

        // Write-ahead audit: persist an intent row before the downstream side effect.
        var audit = new ExecutionAudit
        {
            PrincipalObjectId = principal,
            ToolId = toolId,
            Success = false,
            EventCode = "TOOLS_CALL_STARTED",
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey
        };
        db.Audits.Add(audit);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (audit.IdempotencyKey is not null)
        {
            // The unique key was claimed concurrently. Replay a completed result or reject the in-flight duplicate.
            db.Entry(audit).State = EntityState.Detached;
            var winner = await db.Audits.AsNoTracking()
                .Where(a => a.PrincipalObjectId == principal && a.ToolId == toolId
                            && a.IdempotencyKey == idempotencyKey)
                .SingleOrDefaultAsync(ct);

            if (winner is { Success: true, ResultJson: not null })
                return JsonDocument.Parse(winner.ResultJson).RootElement.Clone();

            throw new InvalidOperationException("A request with the same idempotency key is already in progress or failed.");
        }

        Exception? originalFailure = null;

        try
        {
            var result = await client.CallAsync(
                t.Server,
                McpMethodNames.ToolsCall,
                new
                {
                    name = t.Name,
                    arguments = args
                },
                ct,
                user);

            audit.Success = true;
            audit.EventCode = "TOOLS_CALL_COMPLETED";
            audit.ErrorCode = null;
            audit.ErrorType = null;
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
                audit.ResultJson = result.GetRawText();

            return result;
        }
        catch (Exception ex)
        {
            originalFailure = ex;
            audit.Success = false;
            audit.EventCode = "TOOLS_CALL_FAILED";
            audit.ErrorCode = "DOWNSTREAM_FAILURE";
            audit.ErrorType = ex.GetType().Name;
            // Release the key so a failed attempt can be retried by the client.
            audit.IdempotencyKey = null;
            throw;
        }
        finally
        {
            try
            {
                // Best-effort completion update: do not invert a successful tool outcome
                // if audit persistence is temporarily unavailable.
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch when (originalFailure is not null)
            {
                // Preserve the original downstream exception when audit persistence also fails.
            }
            catch
            {
                // Keep successful downstream result even when completion audit update fails.
            }
        }
    }

    private IQueryable<McpTool> Allowed(string principal)
    {
        return db.Tools.Where(t =>
            t.Enabled && t.Server.Enabled &&
            db.Grants.Any(g => g.McpToolId == t.Id && g.PrincipalObjectId == principal && g.Allowed));
    }
}