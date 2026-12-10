using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Models;
using Microsoft.Identity.Web;

namespace HQ.MCPGateway.Services;

public sealed class EntraDirectoryService(
    IEntraDelegatedTokenService tokenService,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<EntraDirectoryService> logger)
{
    public async Task<List<PrincipalLookupItem>> SearchUsersAsync(
        ClaimsPrincipal user,
        string term,
        CancellationToken ct)
    {
        // Quotes and backslashes would break the Graph $search expression.
        var cleaned = term.Replace("\"", "").Replace("\\", "").Trim();
        if (cleaned.Length < 2)
            return [];

        var scope = configuration["AzureAd:GraphUserReadScope"];
        if (string.IsNullOrWhiteSpace(scope)) scope = "https://graph.microsoft.com/User.ReadBasic.All";

        try
        {
            var token = await tokenService.GetTokenAsync(user, scope);

            var search =
                $"\"displayName:{cleaned}\" OR \"mail:{cleaned}\" OR \"userPrincipalName:{cleaned}\"";

            var client = httpClientFactory.CreateClient("graph");
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                "https://graph.microsoft.com/v1.0/users" +
                "?$select=id,displayName,mail,userPrincipalName&$top=25" +
                "&$search=" + Uri.EscapeDataString(search));

            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", token);

            // $search on directory objects requires eventual consistency.
            request.Headers.Add("ConsistencyLevel", "eventual");

            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);

                logger.LogWarning(
                    "Graph user search failed with status {StatusCode}. Body: {Body}",
                    response.StatusCode,
                    errorBody);

                throw new HttpRequestException(
                    "Graph user search request failed.",
                    null,
                    response.StatusCode);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            if (!document.RootElement.TryGetProperty("value", out var users) ||
                users.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Graph user search payload did not contain a 'value' array.");

            var result = new List<PrincipalLookupItem>();
            foreach (var entry in users.EnumerateArray())
            {
                var item = ToLookupItem(entry);
                if (item is not null)
                    result.Add(item);
            }

            return result;
        }
        catch (MicrosoftIdentityWebChallengeUserException)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogInformation(ex, "Graph user search was canceled.");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unable to search users in Entra directory.");
            throw;
        }
    }

    private static PrincipalLookupItem? ToLookupItem(JsonElement entry)
    {
        var id = entry.TryGetProperty("id", out var idElement)
            ? idElement.GetString()
            : null;

        if (string.IsNullOrWhiteSpace(id))
            return null;

        var displayName = entry.TryGetProperty("displayName", out var displayElement)
            ? displayElement.GetString()
            : null;

        var mail = entry.TryGetProperty("mail", out var mailElement)
            ? mailElement.GetString()
            : null;

        var upn = entry.TryGetProperty("userPrincipalName", out var upnElement)
            ? upnElement.GetString()
            : null;

        var label = displayName;
        if (!string.IsNullOrWhiteSpace(mail))
            label = $"{displayName} ({mail})";
        else if (!string.IsNullOrWhiteSpace(upn)) label = $"{displayName} ({upn})";

        return new PrincipalLookupItem
        {
            ObjectId = id,
            DisplayName = string.IsNullOrWhiteSpace(label) ? id : label
        };
    }

    public async Task<List<PrincipalLookupItem>> ListUsersAsync(
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        var scope = configuration["AzureAd:GraphUserReadScope"];

        if (string.IsNullOrWhiteSpace(scope)) scope = "https://graph.microsoft.com/User.ReadBasic.All";

        try
        {
            logger.LogInformation(
                "Loading Entra users for grants dropdown using scope {Scope}.",
                scope);

            var token = await tokenService.GetTokenAsync(user, scope);

            logger.LogInformation("Graph access token acquired for user listing.");

            var client = httpClientFactory.CreateClient("graph");
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                "https://graph.microsoft.com/v1.0/users?$select=id,displayName,mail,userPrincipalName&$top=999");

            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", token);

            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);

                logger.LogWarning(
                    "Graph users list failed with status {StatusCode}. Body: {Body}",
                    response.StatusCode,
                    errorBody);

                throw new HttpRequestException(
                    "Graph users list request failed.",
                    null,
                    response.StatusCode);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            if (!document.RootElement.TryGetProperty("value", out var users) ||
                users.ValueKind != JsonValueKind.Array)
            {
                logger.LogWarning("Graph users payload did not contain a 'value' array.");
                throw new InvalidOperationException("Graph users payload did not contain a 'value' array.");
            }

            var result = new List<PrincipalLookupItem>();
            foreach (var entry in users.EnumerateArray())
            {
                var item = ToLookupItem(entry);
                if (item is not null)
                    result.Add(item);
            }

            logger.LogInformation(
                "Loaded {Count} users from Entra directory for grants dropdown.",
                result.Count);

            return result;
        }
        catch (MicrosoftIdentityWebChallengeUserException)
        {
            logger.LogInformation(
                "Graph token requires user interaction; re-challenging the user.");
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogInformation(ex, "Graph user listing was canceled.");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unable to load users from Entra directory.");
            throw;
        }
    }
}