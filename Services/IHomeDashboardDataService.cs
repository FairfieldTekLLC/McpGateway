using HQ.MCPGateway.Models;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Contract for building home dashboard data, including the view model and recent blocked-tool records.
/// </summary>
/// <seealso cref="HomeDashboardViewModel"/>
/// <seealso cref="BlockedToolRecordDto"/>
public interface IHomeDashboardDataService
{
    /// <summary>
    /// Builds the home dashboard view model, optionally filtered by a search query.
    /// </summary>
    /// <param name="query">Optional text used to filter dashboard content; <c>null</c> applies no filter.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>The populated <see cref="HomeDashboardViewModel"/>.</returns>
    Task<HomeDashboardViewModel> BuildAsync(string? query, CancellationToken ct);

    /// <summary>
    /// Retrieves the most recent blocked-tool records.
    /// </summary>
    /// <param name="take">The maximum number of records to return.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>A list of up to <paramref name="take"/> <see cref="BlockedToolRecordDto"/> items.</returns>
    Task<List<BlockedToolRecordDto>> GetBlockedToolRecordsAsync(int take, CancellationToken ct);
}
