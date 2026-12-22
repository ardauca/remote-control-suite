namespace RemoteAgent.Configuration;

public class AgentOptions
{
    public const string SectionName = "Agent";

    public string ServerName { get; set; } = Environment.MachineName;
    public int Port { get; set; } = 52520;
    public string AllowOrigin { get; set; } = "*";
    public bool EnableDiscovery { get; set; } = true;
    public int HeartbeatIntervalSeconds { get; set; } = 5;
    public string AuthToken { get; set; } = string.Empty;
    public List<string> AllowedOrigins { get; set; } = new();
    public bool RequireApprovalForNewDevices { get; set; } = true;
    public int TokenInactivityExpiryDays { get; set; } = 90;
    public string Language { get; set; } = "tr";
}
