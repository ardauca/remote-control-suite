using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using RemoteAgent.Network.Protocol;
using RemoteAgent.Platform.Input;
using RemoteAgent.Platform.Media;
using RemoteAgent.Platform.SystemControl;

namespace RemoteAgent.Platform.Deck;

public sealed partial class DeckConfigManager
{
    private const int MaxDeckItems = 40;
    private static readonly HashSet<string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "url", "shortcut", "media", "power"
    };

    private static readonly HashSet<string> AllowedMediaActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "play", "pause", "playpause", "next", "previous", "stop"
    };

    private readonly ILogger<DeckConfigManager> _logger;
    private readonly ISystemControlManager _systemControl;
    private readonly IInputSimulator _inputSimulator;
    private readonly IMediaManager _mediaManager;
    private readonly string _configPath;
    private readonly object _lock = new();
    private List<DeckItem> _items = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColorRegex();

    public DeckConfigManager(
        ILogger<DeckConfigManager> logger,
        ISystemControlManager systemControl,
        IInputSimulator inputSimulator,
        IMediaManager mediaManager)
    {
        _logger = logger;
        _systemControl = systemControl;
        _inputSimulator = inputSimulator;
        _mediaManager = mediaManager;

        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteControlSuite");
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch
        {
            dir = AppContext.BaseDirectory;
        }
        _configPath = Path.Combine(dir, "deck.json");

        LoadOrCreateDefaults();
    }

    public DeckStatePayload GetState()
    {
        lock (_lock)
        {
            return new DeckStatePayload
            {
                Items = _items.Select(CloneItem).ToList()
            };
        }
    }

    public bool TrySaveItems(List<DeckItem>? rawItems, out DeckStatePayload state, out string error)
    {
        state = GetState();
        error = string.Empty;

        if (rawItems == null)
        {
            error = "Missing 'items' array.";
            return false;
        }

        if (rawItems.Count > MaxDeckItems)
        {
            error = $"Deck exceeds maximum of {MaxDeckItems} tiles.";
            return false;
        }

        var validated = new List<DeckItem>(rawItems.Count);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawItems)
        {
            var type = (raw.Type ?? string.Empty).Trim().ToLowerInvariant();
            if (!AllowedTypes.Contains(type))
            {
                error = $"Invalid deck item type '{raw.Type}'.";
                return false;
            }

            var title = (raw.Title ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(title))
            {
                error = "Deck item title cannot be empty.";
                return false;
            }
            if (title.Length > 40) title = title[..40];

            var target = (raw.Target ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(target) || target.Length > 500)
            {
                error = $"Invalid target for deck item '{title}'.";
                return false;
            }

            if (type == "url" && !IsSafeHttpUrl(target))
            {
                error = $"URL target for '{title}' must start with http:// or https://.";
                return false;
            }

            if (type == "shortcut")
            {
                var keys = ParseShortcutKeys(target);
                if (keys.Length == 0 || keys.Length > 8 || keys.Any(k => !_inputSimulator.IsValidKey(k)))
                {
                    error = $"Invalid shortcut keys for '{title}'.";
                    return false;
                }
                target = string.Join("+", keys.Select(k => k.ToUpperInvariant()));
            }

            var id = (raw.Id ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(id) || !seenIds.Add(id))
            {
                id = Guid.NewGuid().ToString("N")[..12];
                seenIds.Add(id);
            }
            if (id.Length > 48) id = id[..48];

            var icon = string.IsNullOrWhiteSpace(raw.Icon) ? "zap" : raw.Icon.Trim();
            if (icon.Length > 32) icon = icon[..32];

            var color = string.IsNullOrWhiteSpace(raw.Color) ? "#38bdf8" : raw.Color.Trim();
            if (!HexColorRegex().IsMatch(color)) color = "#38bdf8";

            validated.Add(new DeckItem
            {
                Id = id,
                Title = title,
                Icon = icon,
                Color = color,
                Type = type,
                Target = target
            });
        }

        lock (_lock)
        {
            _items = validated;
            SaveAtomicInternal();
            state = new DeckStatePayload
            {
                Items = _items.Select(CloneItem).ToList()
            };
        }

        _logger.LogInformation("Saved {Count} Stream Deck tiles to {Path}", validated.Count, _configPath);
        return true;
    }

    public async Task<DeckExecutedPayload> ExecuteAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return new DeckExecutedPayload { Id = string.Empty, Ok = false, Message = "Missing tile id." };
        }

        DeckItem? item;
        lock (_lock)
        {
            item = _items.FirstOrDefault(i => i.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (item != null) item = CloneItem(item);
        }

        if (item == null)
        {
            return new DeckExecutedPayload { Id = id, Ok = false, Message = "Deck tile not found." };
        }

        try
        {
            switch (item.Type.ToLowerInvariant())
            {
                case "app":
                    bool launched = _systemControl.LaunchApp(item.Target);
                    return new DeckExecutedPayload
                    {
                        Id = item.Id,
                        Ok = launched,
                        Message = launched ? $"Launched {item.Title}" : $"Unknown app '{item.Target}'"
                    };

                case "url":
                    if (!IsSafeHttpUrl(item.Target))
                    {
                        return new DeckExecutedPayload { Id = item.Id, Ok = false, Message = "Only http:// and https:// URLs are allowed." };
                    }
                    Process.Start(new ProcessStartInfo { FileName = item.Target, UseShellExecute = true });
                    return new DeckExecutedPayload { Id = item.Id, Ok = true, Message = $"Opened {item.Title}" };

                case "shortcut":
                    var keys = ParseShortcutKeys(item.Target);
                    if (keys.Length == 0 || keys.Length > 8 || keys.Any(k => !_inputSimulator.IsValidKey(k)))
                    {
                        return new DeckExecutedPayload { Id = item.Id, Ok = false, Message = "Invalid shortcut keys." };
                    }
                    _inputSimulator.ExecuteShortcut(keys);
                    return new DeckExecutedPayload { Id = item.Id, Ok = true, Message = $"Sent {item.Target}" };

                case "media":
                    if (!AllowedMediaActions.Contains(item.Target))
                    {
                        return new DeckExecutedPayload { Id = item.Id, Ok = false, Message = $"Invalid media action '{item.Target}'." };
                    }
                    await _mediaManager.ExecuteMediaActionAsync(item.Target);
                    return new DeckExecutedPayload { Id = item.Id, Ok = true, Message = $"Executed media: {item.Target}" };

                case "power":
                    return ExecutePowerAction(item);

                default:
                    return new DeckExecutedPayload { Id = item.Id, Ok = false, Message = $"Unsupported type '{item.Type}'." };
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Deck tile execution failed for {Id} ({Title})", item.Id, item.Title);
            return new DeckExecutedPayload { Id = item.Id, Ok = false, Message = ex.Message };
        }
    }

    private DeckExecutedPayload ExecutePowerAction(DeckItem item)
    {
        switch (item.Target.Trim().ToLowerInvariant())
        {
            case "lock":
                _systemControl.LockWorkstation();
                break;
            case "sleep":
                _systemControl.Sleep();
                break;
            case "displayoff":
                _systemControl.TurnOffDisplay();
                break;
            case "taskmanager":
                _systemControl.OpenTaskManager();
                break;
            case "showdesktop":
                _systemControl.ToggleDesktop();
                break;
            case "taskview":
                _systemControl.OpenTaskView();
                break;
            case "screenshot":
                _systemControl.TakeScreenshot();
                break;
            case "shutdown":
                _systemControl.ShutdownNow();
                break;
            case "restart":
                _systemControl.RestartNow();
                break;
            default:
                return new DeckExecutedPayload { Id = item.Id, Ok = false, Message = $"Unknown power action '{item.Target}'." };
        }

        return new DeckExecutedPayload { Id = item.Id, Ok = true, Message = $"Executed {item.Title}" };
    }

    private void LoadOrCreateDefaults()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    var json = File.ReadAllText(_configPath);
                    var loaded = JsonSerializer.Deserialize<List<DeckItem>>(json, JsonOptions);
                    if (loaded != null && loaded.Count > 0)
                    {
                        _items = loaded;
                        _logger.LogInformation("Loaded {Count} Stream Deck tiles from {Path}", _items.Count, _configPath);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load deck config from {Path}; restoring defaults.", _configPath);
            }

            _items = CreateDefaultItems();
            SaveAtomicInternal();
        }
    }

    private void SaveAtomicInternal()
    {
        try
        {
            var tmp = _configPath + ".tmp";
            var json = JsonSerializer.Serialize(_items, JsonOptions);
            File.WriteAllText(tmp, json);
            File.Move(tmp, _configPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save deck config to {Path}", _configPath);
        }
    }

    private static List<DeckItem> CreateDefaultItems() => new()
    {
        new() { Id = "chrome", Title = "Chrome", Icon = "globe", Color = "#38bdf8", Type = "app", Target = "chrome" },
        new() { Id = "ytmusic", Title = "YT Music", Icon = "music", Color = "#f43f5e", Type = "app", Target = "ytmusic" },
        new() { Id = "vscode", Title = "VS Code", Icon = "code", Color = "#3b82f6", Type = "app", Target = "vscode" },
        new() { Id = "terminal", Title = "Terminal", Icon = "terminal", Color = "#10b981", Type = "app", Target = "terminal" },
        new() { Id = "explorer", Title = "Dosya Gezgini", Icon = "folder", Color = "#f59e0b", Type = "app", Target = "explorer" },
        new() { Id = "taskmanager", Title = "Görev Yöneticisi", Icon = "activity", Color = "#8b5cf6", Type = "power", Target = "taskManager" },
        new() { Id = "desktop", Title = "Masaüstü", Icon = "monitor", Color = "#06b6d4", Type = "power", Target = "showDesktop" },
        new() { Id = "lock", Title = "Kilitle", Icon = "lock", Color = "#ef4444", Type = "power", Target = "lock" }
    };

    private static DeckItem CloneItem(DeckItem item) => new()
    {
        Id = item.Id,
        Title = item.Title,
        Icon = item.Icon,
        Color = item.Color,
        Type = item.Type,
        Target = item.Target
    };

    private static bool IsSafeHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
         uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase));

    private static string[] ParseShortcutKeys(string target) =>
        target.Split(new[] { '+', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
