using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace RemoteAgent.Platform.Input;

public class WindowsInputSimulator : IInputSimulator
{
    private readonly ILogger<WindowsInputSimulator> _logger;
    private static readonly int InputSize = Marshal.SizeOf<NativeMethods.INPUT>();

    // Track keys held per connection: connectionId -> (vk -> pressTime)
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<byte, DateTime>> _connectionKeys = new();
    // Track mouse buttons held per connection: connectionId -> (buttonName -> pressTimeUtc)
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, DateTime>> _connectionMouseButtons = new();
    // Track total active count per key across all connections
    private readonly ConcurrentDictionary<byte, int> _activeKeyRefCounts = new();
    // Track total active count per mouse button across all connections
    private readonly ConcurrentDictionary<string, int> _activeMouseButtonRefCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _mouseStateLock = new();
    private readonly System.Threading.Timer _staleKeyTimer;
    private static readonly TimeSpan MaxKeyHoldDuration = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MaxMouseHoldDuration = TimeSpan.FromSeconds(15);

    private static readonly Dictionary<string, (byte vk, bool extended)> KeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // Modifiers
        { "CTRL", (0x11, false) },
        { "CONTROL", (0x11, false) },
        { "ALT", (0x12, false) },
        { "MENU", (0x12, false) },
        { "SHIFT", (0x10, false) },
        { "WIN", (0x5B, true) },
        { "WINDOWS", (0x5B, true) },
        { "LWIN", (0x5B, true) },
        { "RWIN", (0x5C, true) },

        // Common Keys
        { "ENTER", (0x0D, false) },
        { "RETURN", (0x0D, false) },
        { "BACKSPACE", (0x08, false) },
        { "BACK", (0x08, false) },
        { "TAB", (0x09, false) },
        { "ESC", (0x1B, false) },
        { "ESCAPE", (0x1B, false) },
        { "SPACE", (0x20, false) },
        { "DELETE", (0x2E, true) },
        { "DEL", (0x2E, true) },
        { "INSERT", (0x2D, true) },
        { "INS", (0x2D, true) },
        { "HOME", (0x24, true) },
        { "END", (0x23, true) },
        { "PAGEUP", (0x21, true) },
        { "PGUP", (0x21, true) },
        { "PAGEDOWN", (0x22, true) },
        { "PGDN", (0x22, true) },

        // Arrow Keys
        { "UP", (0x26, true) },
        { "ARROWUP", (0x26, true) },
        { "DOWN", (0x28, true) },
        { "ARROWDOWN", (0x28, true) },
        { "LEFT", (0x25, true) },
        { "ARROWLEFT", (0x25, true) },
        { "RIGHT", (0x27, true) },
        { "ARROWRIGHT", (0x27, true) },

        // Lock & System Keys
        { "CAPSLOCK", (0x14, false) },
        { "CAPITAL", (0x14, false) },
        { "NUMLOCK", (0x90, true) },
        { "SCROLLLOCK", (0x91, false) },
        { "SCROLL", (0x91, false) },
        { "PRINTSCREEN", (0x2C, true) },
        { "PRTSC", (0x2C, true) },
        { "PAUSE", (0x13, false) },
        { "APPS", (0x5D, true) },
        { "CONTEXTMENU", (0x5D, true) },

        // Function Keys F1-F12
        { "F1", (0x70, false) },
        { "F2", (0x71, false) },
        { "F3", (0x72, false) },
        { "F4", (0x73, false) },
        { "F5", (0x74, false) },
        { "F6", (0x75, false) },
        { "F7", (0x76, false) },
        { "F8", (0x77, false) },
        { "F9", (0x78, false) },
        { "F10", (0x79, false) },
        { "F11", (0x7A, false) },
        { "F12", (0x7B, false) },
    };

    static WindowsInputSimulator()
    {
        // Letters A-Z
        for (char c = 'A'; c <= 'Z'; c++)
        {
            KeyMap[c.ToString()] = ((byte)c, false);
        }
        // Numbers 0-9
        for (char c = '0'; c <= '9'; c++)
        {
            KeyMap[c.ToString()] = ((byte)c, false);
        }
    }

    public WindowsInputSimulator(ILogger<WindowsInputSimulator> logger)
    {
        _logger = logger;
        _staleKeyTimer = new System.Threading.Timer(CheckStaleKeys, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    public bool IsValidKey(string key) => !string.IsNullOrWhiteSpace(key) && KeyMap.ContainsKey(key.Trim());

    // ================= MOUSE CONTROLS =================

    public bool MoveMouseRelative(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return true;

        var input = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_MOUSE,
            u = new NativeMethods.InputUnion
            {
                mi = new NativeMethods.MOUSEINPUT
                {
                    dx = dx,
                    dy = dy,
                    dwFlags = (uint)NativeMethods.MouseEventFlags.MOVE,
                    mouseData = 0,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
        var inserted = NativeMethods.SendInput(1, new[] { input }, InputSize);
        if (inserted == 1) return true;

        _logger.LogWarning("Windows rejected relative mouse movement ({Dx}, {Dy}). SendInput inserted {Inserted}; last error: {LastError}",
            dx, dy, inserted, System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        return false;
    }

    public void MoveMouseAbsolute(int x, int y)
    {
        NativeMethods.SetCursorPos(x, y);
    }

    public void MouseDown(string button, string? connectionId = null)
    {
        string normBtn = button?.ToLowerInvariant() ?? "left";
        uint flag = GetMouseDownFlag(normBtn);

        lock (_mouseStateLock)
        {
            if (!string.IsNullOrEmpty(connectionId))
            {
                var btnMap = _connectionMouseButtons.GetOrAdd(
                    connectionId,
                    _ => new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase));
                if (!btnMap.TryAdd(normBtn, DateTime.UtcNow))
                {
                    return; // Already held by this connection
                }

                int refCount = _activeMouseButtonRefCounts.AddOrUpdate(normBtn, 1, (_, c) => c + 1);
                if (refCount == 1)
                {
                    SendMouseInput(flag);
                }
                return;
            }

            _activeMouseButtonRefCounts.AddOrUpdate(normBtn, 1, (_, c) => c + 1);
            SendMouseInput(flag);
        }
    }

    public void MouseUp(string button, string? connectionId = null)
    {
        string normBtn = button?.ToLowerInvariant() ?? "left";
        uint flag = GetMouseUpFlag(normBtn);

        lock (_mouseStateLock)
        {
            if (!string.IsNullOrEmpty(connectionId))
            {
                if (_connectionMouseButtons.TryGetValue(connectionId, out var btnMap) && btnMap.TryRemove(normBtn, out _))
                {
                    int remaining = _activeMouseButtonRefCounts.AddOrUpdate(normBtn, 0, (_, c) => Math.Max(0, c - 1));
                    if (remaining == 0)
                    {
                        SendMouseInput(flag);
                    }
                }
                return;
            }

            _activeMouseButtonRefCounts.AddOrUpdate(normBtn, 0, (_, c) => Math.Max(0, c - 1));
            SendMouseInput(flag);
        }
    }

    public void MouseClick(string button, bool isDouble = false)
    {
        MouseDown(button);
        Thread.Sleep(12);
        MouseUp(button);

        if (isDouble)
        {
            Thread.Sleep(30);
            MouseDown(button);
            Thread.Sleep(12);
            MouseUp(button);
        }
    }

    public void MouseScroll(int deltaX, int deltaY, bool precise = false)
    {
        if (deltaY != 0)
        {
            int amountY = precise
                ? Math.Clamp(deltaY, -1200, 1200)
                : unchecked(deltaY * 120);
            SendMouseInput((uint)NativeMethods.MouseEventFlags.WHEEL, unchecked((uint)amountY));
        }

        if (deltaX != 0)
        {
            int amountX = precise
                ? Math.Clamp(deltaX, -1200, 1200)
                : unchecked(deltaX * 120);
            SendMouseInput((uint)NativeMethods.MouseEventFlags.HWHEEL, unchecked((uint)amountX));
        }
    }

    // ================= KEYBOARD & UNICODE =================

    public void SendText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        var inputs = new List<NativeMethods.INPUT>(text.Length * 2);

        foreach (char c in text)
        {
            // Enter key special handling in text stream
            if (c == '\n' || c == '\r')
            {
                inputs.Add(CreateKeyInput(0x0D, false, false));
                inputs.Add(CreateKeyInput(0x0D, true, false));
                continue;
            }

            // Standard Unicode character (Turkish: ç, ğ, ı, ö, ş, ü, emojis, symbols)
            inputs.Add(new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_KEYBOARD,
                u = new NativeMethods.InputUnion
                {
                    ki = new NativeMethods.KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = (ushort)c,
                        dwFlags = NativeMethods.KEYEVENTF_UNICODE,
                        time = 0,
                        dwExtraInfo = UIntPtr.Zero
                    }
                }
            });

            inputs.Add(new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_KEYBOARD,
                u = new NativeMethods.InputUnion
                {
                    ki = new NativeMethods.KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = (ushort)c,
                        dwFlags = NativeMethods.KEYEVENTF_UNICODE | NativeMethods.KEYEVENTF_KEYUP,
                        time = 0,
                        dwExtraInfo = UIntPtr.Zero
                    }
                }
            });
        }

        NativeMethods.SendInput((uint)inputs.Count, inputs.ToArray(), InputSize);
    }

    public void KeyDown(string key, string? connectionId = null)
    {
        if (!KeyMap.TryGetValue(key.Trim(), out var mapping))
        {
            _logger.LogWarning("Unknown key requested for KeyDown: {Key}", key);
            return;
        }

        if (!string.IsNullOrEmpty(connectionId))
        {
            var connDict = _connectionKeys.GetOrAdd(connectionId, _ => new ConcurrentDictionary<byte, DateTime>());
            connDict[mapping.vk] = DateTime.UtcNow;

            int refCount = _activeKeyRefCounts.AddOrUpdate(mapping.vk, 1, (_, count) => count + 1);
            if (refCount == 1)
            {
                var input = CreateKeyInput(mapping.vk, isKeyUp: false, isExtended: mapping.extended);
                NativeMethods.SendInput(1, new[] { input }, InputSize);
            }
        }
        else
        {
            _activeKeyRefCounts.AddOrUpdate(mapping.vk, 1, (_, count) => count + 1);
            var input = CreateKeyInput(mapping.vk, isKeyUp: false, isExtended: mapping.extended);
            NativeMethods.SendInput(1, new[] { input }, InputSize);
        }
    }

    public void KeyUp(string key, string? connectionId = null)
    {
        if (!KeyMap.TryGetValue(key.Trim(), out var mapping))
        {
            _logger.LogWarning("Unknown key requested for KeyUp: {Key}", key);
            return;
        }

        if (!string.IsNullOrEmpty(connectionId))
        {
            if (_connectionKeys.TryGetValue(connectionId, out var connDict))
            {
                if (connDict.TryRemove(mapping.vk, out _))
                {
                    int remaining = _activeKeyRefCounts.AddOrUpdate(mapping.vk, 0, (_, count) => Math.Max(0, count - 1));
                    if (remaining == 0)
                    {
                        var input = CreateKeyInput(mapping.vk, isKeyUp: true, isExtended: mapping.extended);
                        NativeMethods.SendInput(1, new[] { input }, InputSize);
                    }
                }
            }
        }
        else
        {
            _activeKeyRefCounts.AddOrUpdate(mapping.vk, 0, (_, count) => Math.Max(0, count - 1));
            var input = CreateKeyInput(mapping.vk, isKeyUp: true, isExtended: mapping.extended);
            NativeMethods.SendInput(1, new[] { input }, InputSize);
        }
    }

    public void ReleaseConnectionKeys(string connectionId)
    {
        if (string.IsNullOrEmpty(connectionId)) return;

        // Release keyboard keys held by this connection
        if (_connectionKeys.TryRemove(connectionId, out var heldKeys))
        {
            foreach (var vk in heldKeys.Keys)
            {
                int remaining = _activeKeyRefCounts.AddOrUpdate(vk, 0, (_, count) => Math.Max(0, count - 1));
                if (remaining == 0)
                {
                    NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
                }
            }
            _logger.LogInformation("Released {Count} held keys for disconnected client {ConnectionId}", heldKeys.Count, connectionId);
        }

        // Release mouse buttons held by this connection
        int releasedButtonsCount = 0;
        lock (_mouseStateLock)
        {
            if (_connectionMouseButtons.TryRemove(connectionId, out var heldButtons))
            {
                foreach (var btn in heldButtons.Keys)
                {
                    if (heldButtons.TryRemove(btn, out _))
                    {
                        int remaining = _activeMouseButtonRefCounts.AddOrUpdate(btn, 0, (_, count) => Math.Max(0, count - 1));
                        if (remaining == 0)
                        {
                            SendMouseInput(GetMouseUpFlag(btn));
                        }
                        releasedButtonsCount++;
                    }
                }
            }
        }
        if (releasedButtonsCount > 0)
        {
            _logger.LogInformation("Released {Count} held mouse buttons for disconnected client {ConnectionId}", releasedButtonsCount, connectionId);
        }
    }

    private void CheckStaleKeys(object? state)
    {
        try
        {
            var now = DateTime.UtcNow;
            foreach (var (connId, keys) in _connectionKeys)
            {
                foreach (var (vk, pressTime) in keys)
                {
                    if (now - pressTime > MaxKeyHoldDuration)
                    {
                        if (keys.TryRemove(vk, out _))
                        {
                            int remaining = _activeKeyRefCounts.AddOrUpdate(vk, 0, (_, count) => Math.Max(0, count - 1));
                            if (remaining == 0)
                            {
                                NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
                            }
                            _logger.LogWarning("Safety timeout: Auto-released stale key 0x{Vk:X2} for connection {ConnectionId}", vk, connId);
                        }
                    }
                }
            }

            List<(string connId, string btn)>? expiredButtons = null;
            lock (_mouseStateLock)
            {
                List<string>? emptyConnections = null;
                foreach (var (connId, buttons) in _connectionMouseButtons)
                {
                    foreach (var (btn, pressTime) in buttons)
                    {
                        if (now - pressTime > MaxMouseHoldDuration && buttons.TryRemove(btn, out _))
                        {
                            int remaining = _activeMouseButtonRefCounts.AddOrUpdate(btn, 0, (_, count) => Math.Max(0, count - 1));
                            if (remaining == 0)
                            {
                                SendMouseInput(GetMouseUpFlag(btn));
                            }
                            expiredButtons ??= new List<(string, string)>();
                            expiredButtons.Add((connId, btn));
                        }
                    }

                    if (buttons.IsEmpty)
                    {
                        emptyConnections ??= new List<string>();
                        emptyConnections.Add(connId);
                    }
                }

                if (emptyConnections != null)
                {
                    foreach (var connId in emptyConnections)
                    {
                        _connectionMouseButtons.TryRemove(connId, out _);
                    }
                }
            }

            if (expiredButtons != null)
            {
                foreach (var (connId, btn) in expiredButtons)
                {
                    _logger.LogWarning("Safety timeout: Auto-released stale mouse button '{Button}' for connection {ConnectionId}", btn, connId);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking stale keys and mouse buttons");
        }
    }

    public void ExecuteShortcut(string[] keys)
    {
        if (keys == null || keys.Length == 0) return;

        var validMappings = new List<(byte vk, bool extended)>();
        foreach (var key in keys)
        {
            if (KeyMap.TryGetValue(key.Trim(), out var mapping))
            {
                validMappings.Add(mapping);
            }
            else
            {
                _logger.LogWarning("Shortcut contains unrecognized key: {Key}", key);
                return; // Whitelist security: Abort if any key is invalid
            }
        }

        // 1. Press keys in sequence
        foreach (var m in validMappings)
        {
            var down = CreateKeyInput(m.vk, isKeyUp: false, isExtended: m.extended);
            NativeMethods.SendInput(1, new[] { down }, InputSize);
            Thread.Sleep(10);
        }

        Thread.Sleep(15);

        // 2. Release keys in reverse order
        for (int i = validMappings.Count - 1; i >= 0; i--)
        {
            var m = validMappings[i];
            var up = CreateKeyInput(m.vk, isKeyUp: true, isExtended: m.extended);
            NativeMethods.SendInput(1, new[] { up }, InputSize);
            Thread.Sleep(10);
        }
    }

    public void ReleaseAllKeys()
    {
        // 1. Release all tracked keyboard keys across all connections
        foreach (var (_, heldKeys) in _connectionKeys)
        {
            foreach (var vk in heldKeys.Keys)
            {
                NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
        }
        _connectionKeys.Clear();

        // Release any remaining active ref-counted keys
        foreach (var (vk, count) in _activeKeyRefCounts)
        {
            if (count > 0)
            {
                NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
        }
        _activeKeyRefCounts.Clear();

        // 2. Release all tracked and active ref-counted mouse buttons (once per distinct button)
        lock (_mouseStateLock)
        {
            var buttonsToRelease = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (_, heldButtons) in _connectionMouseButtons)
            {
                foreach (var btn in heldButtons.Keys)
                {
                    buttonsToRelease.Add(btn);
                }
            }
            _connectionMouseButtons.Clear();

            foreach (var (btn, count) in _activeMouseButtonRefCounts)
            {
                if (count > 0)
                {
                    buttonsToRelease.Add(btn);
                }
            }
            _activeMouseButtonRefCounts.Clear();

            foreach (var btn in buttonsToRelease)
            {
                SendMouseInput(GetMouseUpFlag(btn));
            }
        }

        _logger.LogInformation("All tracked remote held keys and mouse buttons released safely without phantom events.");
    }

    private void SendMouseInput(uint flags, uint mouseData = 0, int dx = 0, int dy = 0)
    {
        var input = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_MOUSE,
            u = new NativeMethods.InputUnion
            {
                mi = new NativeMethods.MOUSEINPUT
                {
                    dx = dx,
                    dy = dy,
                    mouseData = mouseData,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
        var inserted = NativeMethods.SendInput(1, new[] { input }, InputSize);
        if (inserted != 1)
        {
            _logger.LogWarning("Windows rejected mouse input (flags=0x{Flags:X}, data={Data}). SendInput inserted {Inserted}; last error: {LastError}",
                flags, mouseData, inserted, Marshal.GetLastWin32Error());
        }
    }

    private static uint GetMouseDownFlag(string button) => button.ToLowerInvariant() switch
    {
        "right" => (uint)NativeMethods.MouseEventFlags.RIGHTDOWN,
        "middle" => (uint)NativeMethods.MouseEventFlags.MIDDLEDOWN,
        _ => (uint)NativeMethods.MouseEventFlags.LEFTDOWN
    };

    private static uint GetMouseUpFlag(string button) => button.ToLowerInvariant() switch
    {
        "right" => (uint)NativeMethods.MouseEventFlags.RIGHTUP,
        "middle" => (uint)NativeMethods.MouseEventFlags.MIDDLEUP,
        _ => (uint)NativeMethods.MouseEventFlags.LEFTUP
    };

    private static NativeMethods.INPUT CreateKeyInput(byte vk, bool isKeyUp, bool isExtended)
    {
        uint flags = 0;
        if (isKeyUp) flags |= NativeMethods.KEYEVENTF_KEYUP;
        if (isExtended) flags |= NativeMethods.KEYEVENTF_EXTENDEDKEY;

        return new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_KEYBOARD,
            u = new NativeMethods.InputUnion
            {
                ki = new NativeMethods.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
    }
}
