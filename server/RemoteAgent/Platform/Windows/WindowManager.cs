using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using RemoteAgent.Network.Protocol;

namespace RemoteAgent.Platform.Windows;

public sealed class WindowManager
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExAppWindow = 0x00040000;
    private const int DwmwaCloaked = 14;
    private const uint WmClose = 0x0010;
    private const int SwRestore = 9;
    private const int SwMinimize = 6;
    private const int SwMaximize = 3;

    private static readonly HashSet<string> CriticalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "csrss", "wininit", "winlogon",
        "services", "lsass", "smss", "dwm", "explorer"
    };

    private readonly ILogger<WindowManager> _logger;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    public WindowManager(ILogger<WindowManager> logger)
    {
        _logger = logger;
    }

    public WindowsStatePayload ListWindows()
    {
        var results = new List<WindowInfoItem>();
        var foreground = GetForegroundWindow();
        var selfPid = Environment.ProcessId;
        var processNameCache = new Dictionary<int, string>();

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;

            int len = GetWindowTextLength(hWnd);
            if (len <= 0) return true;

            long exStyle = GetWindowExStyle(hWnd);
            bool isTool = (exStyle & WsExToolWindow) != 0 && (exStyle & WsExAppWindow) == 0;
            if (isTool) return true;

            try
            {
                if (DwmGetWindowAttribute(hWnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                {
                    return true;
                }
            }
            catch
            {
            }

            GetWindowThreadProcessId(hWnd, out uint rawPid);
            int pid = (int)rawPid;
            if (pid == 0 || pid == selfPid) return true;

            var sb = new StringBuilder(Math.Min(len + 1, 512));
            GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title)) return true;

            if (!processNameCache.TryGetValue(pid, out var processName))
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    processName = proc.ProcessName;
                }
                catch
                {
                    processName = "unknown";
                }
                processNameCache[pid] = processName;
            }

            results.Add(new WindowInfoItem
            {
                Hwnd = hWnd.ToInt64().ToString(CultureInfo.InvariantCulture),
                Pid = pid,
                Title = title,
                ProcessName = processName,
                IsMinimized = IsIconic(hWnd),
                IsMaximized = IsZoomed(hWnd),
                IsForeground = hWnd == foreground
            });

            return true;
        }, IntPtr.Zero);

        return new WindowsStatePayload
        {
            Windows = results
                .OrderByDescending(w => w.IsForeground)
                .ThenBy(w => w.ProcessName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    public bool FocusWindow(string? hwndStr)
    {
        if (!TryParseValidWindow(hwndStr, out var hWnd)) return false;

        if (IsIconic(hWnd))
        {
            ShowWindow(hWnd, SwRestore);
        }
        BringWindowToTop(hWnd);
        return SetForegroundWindow(hWnd);
    }

    public bool MinimizeWindow(string? hwndStr)
    {
        if (!TryParseValidWindow(hwndStr, out var hWnd)) return false;
        return ShowWindow(hWnd, SwMinimize);
    }

    public bool MaximizeWindow(string? hwndStr)
    {
        if (!TryParseValidWindow(hwndStr, out var hWnd)) return false;
        return ShowWindow(hWnd, IsZoomed(hWnd) ? SwRestore : SwMaximize);
    }

    public bool CloseWindow(string? hwndStr, bool force)
    {
        if (!TryParseValidWindow(hwndStr, out var hWnd)) return false;

        if (!force)
        {
            return PostMessage(hWnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        }

        GetWindowThreadProcessId(hWnd, out uint rawPid);
        int pid = (int)rawPid;
        if (pid <= 4 || pid == Environment.ProcessId)
        {
            _logger.LogWarning("Refused force-close for protected PID {Pid}", pid);
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            if (CriticalProcesses.Contains(proc.ProcessName))
            {
                _logger.LogWarning("Refused force-close for critical process '{ProcessName}' (PID {Pid})", proc.ProcessName, pid);
                return false;
            }

            _logger.LogWarning("Force-closing process '{ProcessName}' (PID {Pid}) via Window Switcher", proc.ProcessName, pid);
            proc.Kill(entireProcessTree: false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to force-close PID {Pid}", pid);
            return false;
        }
    }

    private static bool TryParseValidWindow(string? hwndStr, out IntPtr hWnd)
    {
        hWnd = IntPtr.Zero;
        if (string.IsNullOrWhiteSpace(hwndStr)) return false;
        if (!long.TryParse(hwndStr.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long val) || val == 0)
        {
            return false;
        }

        var candidate = new IntPtr(val);
        if (!IsWindow(candidate)) return false;

        hWnd = candidate;
        return true;
    }

    private static long GetWindowExStyle(IntPtr hWnd) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, GwlExStyle).ToInt64() : GetWindowLong32(hWnd, GwlExStyle);
}
