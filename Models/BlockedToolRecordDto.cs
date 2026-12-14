namespace HQ.MCPGateway.Models;

/// <summary>
/// A row in the blocked-tool report, describing one denied tool call.
/// </summary>
public sealed class BlockedToolRecordDto
{
    public DateTimeOffset Timestamp { get; set; }
    public string UserLabel { get; set; } = "Unknown";
    public string ServerLabel { get; set; } = "Unknown Server";
    public string ToolLabel { get; set; } = "(n/a)";
    public string Action { get; set; } = "Tool Call";
    public string ErrorCode { get; set; } = "ACCESS_DENIED";
}
