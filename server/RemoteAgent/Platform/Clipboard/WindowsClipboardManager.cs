using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Extensions.Logging;
using RemoteAgent.Network.Protocol;

namespace RemoteAgent.Platform.Clipboard;

public sealed class WindowsClipboardManager : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private const int MaxClipboardChars = 32_768; // 64 KB in UTF-16
    private const int DebounceMs = 300;
    private static readonly IntPtr HwndMessage = new(-3);

    private readonly ILogger<WindowsClipboardManager> _logger;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly object _stateLock = new();

    private Thread? _staThread;
    private ClipboardListenerForm? _listenerForm;
    private System.Threading.Timer? _debounceTimer;
    private bool _disposed;

    private string? _lastSelfWrittenText;
    private long _ignoreSelfWriteUntilTick;
    private string? _lastObservedText;
    private long _lastUpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public event Action<ClipboardStatePayload>? ClipboardChanged;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    public WindowsClipboardManager(ILogger<WindowsClipboardManager> logger)
    {
        _logger = logger;
        StartListenerThread();
    }

    private void StartListenerThread()
    {
        try
        {
            _staThread = new Thread(() =>
            {
                try
                {
                    _listenerForm = new ClipboardListenerForm(OnClipboardUpdateMessage, _logger);
                    _ = _listenerForm.Handle; // Force handle creation for AddClipboardFormatListener
                    _ready.Set();
                    Application.Run();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Clipboard listener STA thread could not initialize (continuing without live clipboard push).");
                    _ready.Set();
                }
                finally
                {
                    try
                    {
                        _listenerForm?.Dispose();
                    }
                    catch
                    {
                    }
                    _listenerForm = null;
                }
            })
            {
                IsBackground = true,
                Name = "RemoteAgent.ClipboardSTA"
            };
            _staThread.SetApartmentState(ApartmentState.STA);
            _staThread.Start();
            _ready.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to start clipboard listener thread.");
        }
    }

    public ClipboardStatePayload GetText()
    {
        var raw = InvokeOnSta(() =>
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    return System.Windows.Forms.Clipboard.ContainsText()
                        ? System.Windows.Forms.Clipboard.GetText(TextDataFormat.UnicodeText)
                        : string.Empty;
                }
                catch (ExternalException)
                {
                    Thread.Sleep(15);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to read clipboard text.");
                    return string.Empty;
                }
            }
            return string.Empty;
        }, string.Empty);

        var (text, truncated) = TruncateUtf16Safe(raw, MaxClipboardChars);
        long updatedAt;
        lock (_stateLock)
        {
            updatedAt = _lastUpdatedAt;
        }

        return new ClipboardStatePayload
        {
            Text = text,
            UpdatedAt = updatedAt,
            Truncated = truncated
        };
    }

    public ClipboardStatePayload SetText(string? input)
    {
        var (text, truncated) = TruncateUtf16Safe(input ?? string.Empty, MaxClipboardChars);
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (_stateLock)
        {
            _lastSelfWrittenText = text;
            _lastObservedText = text;
            _ignoreSelfWriteUntilTick = Environment.TickCount64 + 1000;
            _lastUpdatedAt = nowUnix;
        }

        InvokeOnSta(() =>
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (string.IsNullOrEmpty(text))
                    {
                        System.Windows.Forms.Clipboard.Clear();
                    }
                    else
                    {
                        System.Windows.Forms.Clipboard.SetText(text, TextDataFormat.UnicodeText);
                    }
                    return true;
                }
                catch (ExternalException)
                {
                    Thread.Sleep(15);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to write clipboard text.");
                    return false;
                }
            }
            return false;
        }, false);

        return new ClipboardStatePayload
        {
            Text = text,
            UpdatedAt = nowUnix,
            Truncated = truncated
        };
    }

    private void OnClipboardUpdateMessage()
    {
        if (_disposed) return;

        lock (_stateLock)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = new System.Threading.Timer(_ => HandleDebouncedClipboardChange(), null, DebounceMs, Timeout.Infinite);
        }
    }

    private void HandleDebouncedClipboardChange()
    {
        if (_disposed) return;

        try
        {
            var payload = GetText();
            bool shouldEmit;
            lock (_stateLock)
            {
                bool isSelfWrite = Environment.TickCount64 <= _ignoreSelfWriteUntilTick &&
                                   string.Equals(payload.Text, _lastSelfWrittenText, StringComparison.Ordinal);
                if (isSelfWrite)
                {
                    shouldEmit = false;
                }
                else if (string.Equals(payload.Text, _lastObservedText, StringComparison.Ordinal))
                {
                    shouldEmit = false;
                }
                else
                {
                    _lastObservedText = payload.Text;
                    _lastUpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    payload.UpdatedAt = _lastUpdatedAt;
                    shouldEmit = true;
                }
            }

            if (shouldEmit)
            {
                ClipboardChanged?.Invoke(payload);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error processing debounced clipboard update.");
        }
    }

    private T InvokeOnSta<T>(Func<T> action, T fallback)
    {
        var form = _listenerForm;
        if (form == null || _disposed || !form.IsHandleCreated)
        {
            return fallback;
        }

        try
        {
            if (form.InvokeRequired)
            {
                return (T)form.Invoke(action);
            }
            return action();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "STA clipboard invocation failed.");
            return fallback;
        }
    }

    private static (string Text, bool Truncated) TruncateUtf16Safe(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (string.Empty, false);
        }

        if (text.Length <= maxChars)
        {
            return (text, false);
        }

        int cut = maxChars;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return (text[..cut], true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_stateLock)
        {
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }

        var form = _listenerForm;
        if (form != null && form.IsHandleCreated)
        {
            try
            {
                form.BeginInvoke(new Action(() =>
                {
                    try { form.Close(); } catch { }
                    Application.ExitThread();
                }));
            }
            catch
            {
            }
        }

        _ready.Dispose();
    }

    private sealed class ClipboardListenerForm : Form
    {
        private readonly Action _onClipboardUpdate;
        private readonly ILogger _logger;
        private bool _registered;

        public ClipboardListenerForm(Action onClipboardUpdate, ILogger logger)
        {
            _onClipboardUpdate = onClipboardUpdate;
            _logger = logger;
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Size = System.Drawing.Size.Empty;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Parent = HwndMessage;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                _registered = AddClipboardFormatListener(Handle);
                if (!_registered)
                {
                    _logger.LogWarning("AddClipboardFormatListener returned false (error {Error}).", Marshal.GetLastWin32Error());
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AddClipboardFormatListener failed.");
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmClipboardUpdate)
            {
                _onClipboardUpdate();
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _registered && IsHandleCreated)
            {
                try
                {
                    RemoveClipboardFormatListener(Handle);
                }
                catch
                {
                }
                _registered = false;
            }
            base.Dispose(disposing);
        }
    }
}
