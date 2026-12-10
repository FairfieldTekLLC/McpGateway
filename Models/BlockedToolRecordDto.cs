namespace HQ.MCPGateway.Models;

public sealed class BlockedToolRecordDto
{
    public DateTimeOffset Timestamp { get; set; }
    public string UserLabel { get; set; } = "Unknown";
    public string ServerLabel { get; set; } = "Unknown Server";
    public string ToolLabel { get; set; } = "(n/a)";
    public string Action { get; set; } = "Tool Call";
    public string ErrorCode { get; set; } = "DOWNSTREAM_FAILURE";
}
