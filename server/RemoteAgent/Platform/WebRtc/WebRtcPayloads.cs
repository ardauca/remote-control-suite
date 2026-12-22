using System.Text.Json.Serialization;

namespace RemoteAgent.Platform.WebRtc;

public sealed class WebRtcCapabilitiesPayload
{
    [JsonPropertyName("videoSupported")]
    public bool VideoSupported { get; set; }

    [JsonPropertyName("videoCodec")]
    public string? VideoCodec { get; set; }

    [JsonPropertyName("audioOutSupported")]
    public bool AudioOutSupported { get; set; }

    [JsonPropertyName("micInSupported")]
    public bool MicInSupported { get; set; }

    [JsonPropertyName("virtualMicDevice")]
    public string? VirtualMicDevice { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

public sealed class WebRtcSdpPayload
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "answer";

    [JsonPropertyName("sdp")]
    public string Sdp { get; set; } = string.Empty;
}

public sealed class WebRtcIceCandidatePayload
{
    [JsonPropertyName("candidate")]
    public string Candidate { get; set; } = string.Empty;

    [JsonPropertyName("sdpMid")]
    public string? SdpMid { get; set; }

    [JsonPropertyName("sdpMLineIndex")]
    public int? SdpMLineIndex { get; set; }
}
