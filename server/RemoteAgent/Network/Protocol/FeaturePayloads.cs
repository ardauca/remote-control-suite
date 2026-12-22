using System.Text.Json.Serialization;

namespace RemoteAgent.Network.Protocol;

public class ClipboardStatePayload
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }

    [JsonPropertyName("truncated")]
    public bool Truncated { get; set; }
}

public class DeckItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("icon")]
    public string Icon { get; set; } = "zap";

    [JsonPropertyName("color")]
    public string Color { get; set; } = "#38bdf8";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "app"; // app, url, shortcut, media, power

    [JsonPropertyName("target")]
    public string Target { get; set; } = string.Empty;
}

public class DeckStatePayload
{
    [JsonPropertyName("items")]
    public List<DeckItem> Items { get; set; } = new();
}

public class DeckExecutedPayload
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;
}

public class WindowInfoItem
{
    [JsonPropertyName("hwnd")]
    public string Hwnd { get; set; } = string.Empty;

    [JsonPropertyName("pid")]
    public int Pid { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("processName")]
    public string ProcessName { get; set; } = string.Empty;

    [JsonPropertyName("isMinimized")]
    public bool IsMinimized { get; set; }

    [JsonPropertyName("isMaximized")]
    public bool IsMaximized { get; set; }

    [JsonPropertyName("isForeground")]
    public bool IsForeground { get; set; }
}

public class WindowsStatePayload
{
    [JsonPropertyName("windows")]
    public List<WindowInfoItem> Windows { get; set; } = new();
}

public class DiskInfoItem
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("totalGb")]
    public double TotalGb { get; set; }

    [JsonPropertyName("freeGb")]
    public double FreeGb { get; set; }

    [JsonPropertyName("usedPercent")]
    public double UsedPercent { get; set; }
}

public class TelemetryStatePayload
{
    [JsonPropertyName("cpuPercent")]
    public double CpuPercent { get; set; }

    [JsonPropertyName("ramUsedGb")]
    public double RamUsedGb { get; set; }

    [JsonPropertyName("ramTotalGb")]
    public double RamTotalGb { get; set; }

    [JsonPropertyName("ramPercent")]
    public double RamPercent { get; set; }

    [JsonPropertyName("disks")]
    public List<DiskInfoItem> Disks { get; set; } = new();

    [JsonPropertyName("netRxKbps")]
    public double NetRxKbps { get; set; }

    [JsonPropertyName("netTxKbps")]
    public double NetTxKbps { get; set; }

    [JsonPropertyName("uptimeSeconds")]
    public long UptimeSeconds { get; set; }

    [JsonPropertyName("gpuName")]
    public string? GpuName { get; set; }

    [JsonPropertyName("gpuPercent")]
    public double? GpuPercent { get; set; }

    [JsonPropertyName("brightness")]
    public int? Brightness { get; set; }

    [JsonPropertyName("brightnessSupported")]
    public bool BrightnessSupported { get; set; }

    [JsonPropertyName("timestamp")]
    public long Timestamp { get; set; }
}

public class FileRootInfo
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;
}

public class FileRootsResponse
{
    [JsonPropertyName("roots")]
    public List<FileRootInfo> Roots { get; set; } = new();

    [JsonPropertyName("uploadDir")]
    public string UploadDir { get; set; } = string.Empty;
}

public class FileEntryInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("isDir")]
    public bool IsDir { get; set; }

    [JsonPropertyName("sizeBytes")]
    public long SizeBytes { get; set; }

    [JsonPropertyName("modifiedAt")]
    public long ModifiedAt { get; set; }

    [JsonPropertyName("relPath")]
    public string RelPath { get; set; } = string.Empty;
}

public class FileListResponse
{
    [JsonPropertyName("root")]
    public string Root { get; set; } = string.Empty;

    [JsonPropertyName("subPath")]
    public string SubPath { get; set; } = string.Empty;

    [JsonPropertyName("entries")]
    public List<FileEntryInfo> Entries { get; set; } = new();
}

public class UploadedFileInfo
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("sizeBytes")]
    public long SizeBytes { get; set; }

    [JsonPropertyName("relPath")]
    public string RelPath { get; set; } = string.Empty;
}

public class FileUploadResponse
{
    [JsonPropertyName("uploaded")]
    public List<UploadedFileInfo> Uploaded { get; set; } = new();
}
