using HQ.MCPGateway.Models;

namespace HQ.MCPGateway.Services;

public interface IHomeDashboardDataService
{
    Task<HomeDashboardViewModel> BuildAsync(string? query, CancellationToken ct);
    Task<List<BlockedToolRecordDto>> GetBlockedToolRecordsAsync(int take, CancellationToken ct);
}
