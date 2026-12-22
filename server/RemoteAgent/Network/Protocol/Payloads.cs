using System.Text.Json.Serialization;

namespace RemoteAgent.Network.Protocol;

public class PingPayload
{
    [JsonPropertyName("clientTime")]
    public long ClientTime { get; set; }
}

public class PongPayload
{
    [JsonPropertyName("clientTime")]
    public long ClientTime { get; set; }

    [JsonPropertyName("serverTime")]
    public long ServerTime { get; set; }
}

public class ServerHelloPayload
{
    [JsonPropertyName("serverName")]
    public string ServerName { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("os")]
    public string Os { get; set; } = string.Empty;

    [JsonPropertyName("capabilities")]
    public List<string> Capabilities { get; set; } = new();
}

public class ErrorPayload
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("originalAction")]
    public string? OriginalAction { get; set; }
}

public class MouseMovePayload
{
    [JsonPropertyName("dx")]
    public int Dx { get; set; }

    [JsonPropertyName("dy")]
    public int Dy { get; set; }
}

public class MouseClickPayload
{
    [JsonPropertyName("button")]
    public string Button { get; set; } = "left";

    [JsonPropertyName("double")]
    public bool Double { get; set; }
}

public class MouseScrollPayload
{
    [JsonPropertyName("dx")]
    public int Dx { get; set; }

    [JsonPropertyName("dy")]
    public int Dy { get; set; }
}

public class KeyboardTextPayload
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

public class KeyboardKeyPayload
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;
}

public class KeyboardShortcutPayload
{
    [JsonPropertyName("keys")]
    public string[] Keys { get; set; } = Array.Empty<string>();
}

public class VolumeSetMasterPayload
{
    [JsonPropertyName("volume")]
    public float Volume { get; set; } // 0 - 100

    [JsonPropertyName("mute")]
    public bool? Mute { get; set; }
}

public class VolumeSetSessionPayload
{
    [JsonPropertyName("sessionId")]
    public string SessionId { get; set; } = string.Empty;

    [JsonPropertyName("volume")]
    public float Volume { get; set; } // 0 - 100

    [JsonPropertyName("mute")]
    public bool? Mute { get; set; }
}

public class AudioSessionItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("processId")]
    public int ProcessId { get; set; }

    [JsonPropertyName("volume")]
    public float Volume { get; set; }

    [JsonPropertyName("isMuted")]
    public bool IsMuted { get; set; }
}

public class VolumeStatePayload
{
    [JsonPropertyName("masterVolume")]
    public float MasterVolume { get; set; }

    [JsonPropertyName("isMuted")]
    public bool IsMuted { get; set; }

    [JsonPropertyName("sessions")]
    public List<AudioSessionItem> Sessions { get; set; } = new();
}

public class MediaActionPayload
{
    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty; // play, pause, playPause, next, previous, stop
}

public class MediaNowPlayingPayload
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = string.Empty;

    [JsonPropertyName("album")]
    public string Album { get; set; } = string.Empty;

    [JsonPropertyName("isPlaying")]
    public bool IsPlaying { get; set; }

    [JsonPropertyName("sourceApp")]
    public string? SourceApp { get; set; }
}

// Power & System Controls (Phase 6)
public class PowerActionPayload
{
    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty; // lock, sleep, displayOff, taskManager, showDesktop, taskView, screenshot, shutdown, restart
}

public class PowerSchedulePayload
{
    [JsonPropertyName("action")]
    public string Action { get; set; } = "shutdown"; // shutdown, restart

    [JsonPropertyName("timeoutSeconds")]
    public int TimeoutSeconds { get; set; } // e.g. 1800 (30 min)
}

public class PowerStatusPayload
{
    [JsonPropertyName("isActive")]
    public bool IsActive { get; set; }

    [JsonPropertyName("action")]
    public string Action { get; set; } = "none"; // shutdown, restart, none

    [JsonPropertyName("totalSeconds")]
    public int TotalSeconds { get; set; }

    [JsonPropertyName("remainingSeconds")]
    public int RemainingSeconds { get; set; }

    [JsonPropertyName("targetTimeUtc")]
    public DateTime? TargetTimeUtc { get; set; }
}

// Auth & Security
public class AuthPairPayload
{
    [JsonPropertyName("pin")]
    public string Pin { get; set; } = string.Empty;

    [JsonPropertyName("deviceName")]
    public string DeviceName { get; set; } = string.Empty;
}

public class AuthLoginPayload
{
    [JsonPropertyName("token")]
    public string Token { get; set; } = string.Empty;
}

public class AuthResultPayload
{
    [JsonPropertyName("authenticated")]
    public bool Authenticated { get; set; }

    [JsonPropertyName("token")]
    public string? Token { get; set; }

    [JsonPropertyName("deviceId")]
    public string? DeviceId { get; set; }

    [JsonPropertyName("deviceName")]
    public string? DeviceName { get; set; }

    [JsonPropertyName("capabilities")]
    public List<string> Capabilities { get; set; } = new();

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;
}

public class AuthStatusPayload
{
    [JsonPropertyName("authenticated")]
    public bool Authenticated { get; set; }

    [JsonPropertyName("deviceId")]
    public string? DeviceId { get; set; }

    [JsonPropertyName("deviceName")]
    public string? DeviceName { get; set; }

    [JsonPropertyName("capabilities")]
    public List<string> Capabilities { get; set; } = new();
}

// Screen Mirroring & Stream (Phase 7)
public class ScreenStartPayload
{
    [JsonPropertyName("fps")]
    public int Fps { get; set; } = 10; // 5 - 30

    [JsonPropertyName("quality")]
    public int Quality { get; set; } = 60; // 20 - 90

    [JsonPropertyName("scale")]
    public float Scale { get; set; } = 0.66f; // 0.5 - 1.0

    [JsonPropertyName("monitorIndex")]
    public int MonitorIndex { get; set; } = 0;
}

public class ScreenTouchPayload
{
    [JsonPropertyName("normX")]
    public float NormX { get; set; } // 0.0 - 1.0

    [JsonPropertyName("normY")]
    public float NormY { get; set; } // 0.0 - 1.0

    [JsonPropertyName("type")]
    public string Type { get; set; } = "click"; // click, double, right, down, up, move

    [JsonPropertyName("button")]
    public string Button { get; set; } = "left"; // left, right, middle
}

public class ScreenTelemetryPayload
{
    [JsonPropertyName("actualFps")]
    public int ActualFps { get; set; }

    [JsonPropertyName("droppedFrames")]
    public int DroppedFrames { get; set; }

    [JsonPropertyName("bytesPerSecond")]
    public long BytesPerSecond { get; set; }

    [JsonPropertyName("estimatedMbPerMinute")]
    public double EstimatedMbPerMinute { get; set; }

    [JsonPropertyName("estimatedGbPerHour")]
    public double EstimatedGbPerHour { get; set; }

    [JsonPropertyName("queueDepth")]
    public int QueueDepth { get; set; }

    [JsonPropertyName("captureDurationMs")]
    public long CaptureDurationMs { get; set; }

    [JsonPropertyName("encodeDurationMs")]
    public long EncodeDurationMs { get; set; }

    [JsonPropertyName("sendDurationMs")]
    public long SendDurationMs { get; set; }

    [JsonPropertyName("engine")]
    public string Engine { get; set; } = "GDI";

    [JsonPropertyName("effectiveScale")]
    public float EffectiveScale { get; set; } = 1.0f;

    [JsonPropertyName("effectiveQuality")]
    public int EffectiveQuality { get; set; } = 60;

    [JsonPropertyName("monitorIndex")]
    public int MonitorIndex { get; set; }
}



