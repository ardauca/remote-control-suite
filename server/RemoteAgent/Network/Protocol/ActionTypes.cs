namespace RemoteAgent.Network.Protocol;

public static class ActionTypes
{
    public const string SystemPing = "system.ping";
    public const string SystemPong = "system.pong";
    public const string SystemHello = "system.hello";
    public const string SystemError = "system.error";
    public const string SystemLaunchApp = "system.launchApp";

    // Mouse & Touchpad (Phase 3)
    public const string MouseMove = "mouse.move";
    public const string MouseClick = "mouse.click";
    public const string MouseDown = "mouse.down";
    public const string MouseUp = "mouse.up";
    public const string MouseScroll = "mouse.scroll";

    // Keyboard & Modifiers (Phase 4)
    public const string KeyboardText = "keyboard.text";
    public const string KeyboardKeyDown = "keyboard.keyDown";
    public const string KeyboardKeyUp = "keyboard.keyUp";
    public const string KeyboardShortcut = "keyboard.shortcut";
    public const string KeyboardReleaseAll = "keyboard.releaseAll";

    // Media & Volume (Phase 5)
    public const string VolumeSetMaster = "volume.setMaster";
    public const string VolumeSetSession = "volume.setSession";
    public const string VolumeRequestState = "volume.requestState";
    public const string VolumeState = "volume.state";

    public const string MediaAction = "media.action";
    public const string MediaRequestNowPlaying = "media.requestNowPlaying";
    public const string MediaNowPlaying = "media.nowPlaying";

    // Power & System Controls (Phase 6)
    public const string PowerAction = "power.action";
    public const string PowerSchedule = "power.schedule";
    public const string PowerCancel = "power.cancel";
    public const string PowerRequestStatus = "power.requestStatus";
    public const string PowerStatus = "power.status";

    // Auth & Pairing (WAN & LAN Security)
    public const string AuthPair = "auth.pair";
    public const string AuthLogin = "auth.login";
    public const string AuthResult = "auth.result";
    public const string AuthStatus = "auth.status";
    public const string AuthRevokeAll = "auth.revokeAll";

    // Screen Mirroring & Stream (Phase 7)
    public const string ScreenStart = "screen.start";
    public const string ScreenStop = "screen.stop";
    public const string ScreenSnapshot = "screen.snapshot";
    public const string ScreenTouch = "screen.touch";
    public const string ScreenTextInputFocus = "screen.textInputFocus";
    public const string ScreenTelemetry = "screen.telemetry";
    public const string ScreenMonitors = "screen.monitors";

    // Clipboard Sync (Phase 8)
    public const string ClipboardGet = "clipboard.get";
    public const string ClipboardSet = "clipboard.set";
    public const string ClipboardState = "clipboard.state";
    public const string ClipboardChanged = "clipboard.changed";

    // Stream Deck (Phase 8)
    public const string DeckGet = "deck.get";
    public const string DeckSave = "deck.save";
    public const string DeckState = "deck.state";
    public const string DeckExecute = "deck.execute";
    public const string DeckExecuted = "deck.executed";

    // Window Switcher (Phase 8)
    public const string WindowsList = "windows.list";
    public const string WindowsState = "windows.state";
    public const string WindowsFocus = "windows.focus";
    public const string WindowsMinimize = "windows.minimize";
    public const string WindowsMaximize = "windows.maximize";
    public const string WindowsClose = "windows.close";

    // System Telemetry & Display (Phase 8)
    public const string TelemetrySubscribe = "telemetry.subscribe";
    public const string TelemetryUnsubscribe = "telemetry.unsubscribe";
    public const string TelemetryRequest = "telemetry.request";
    public const string TelemetryState = "telemetry.state";
    public const string DisplaySetBrightness = "display.setBrightness";

    // WebRTC & Audio Streaming (Phase 9)
    public const string WebRtcCapabilities = "webrtc.capabilities";
    public const string WebRtcOffer = "webrtc.offer";
    public const string WebRtcAnswer = "webrtc.answer";
    public const string WebRtcIce = "webrtc.ice";
    public const string WebRtcStop = "webrtc.stop";
    public const string AudioStart = "audio.start";
    public const string AudioStop = "audio.stop";
}
