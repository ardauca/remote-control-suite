using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using RemoteAgent.Network.Protocol;

namespace RemoteAgent.Platform.Files;

public sealed class FileTransferService
{
    public const long MaxUploadSizeBytes = 250L * 1024 * 1024; // 250 MB

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly ILogger<FileTransferService> _logger;
    private readonly List<FileRootInfo> _roots;
    private readonly string _downloadsRootPath;
    private readonly string _uploadDir;

    public FileTransferService(ILogger<FileTransferService> logger)
    {
        _logger = logger;
        _roots = new List<FileRootInfo>();

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _downloadsRootPath = Path.Combine(userProfile, "Downloads");
        _uploadDir = Path.Combine(_downloadsRootPath, "RemoteSuite");

        TryAddRoot("desktop", "Masaüstü", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        TryAddRoot("downloads", "İndirilenler", _downloadsRootPath);
        TryAddRoot("documents", "Belgeler", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        TryAddRoot("pictures", "Resimler", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));

        LoadExtraRoots();
        EnsureUploadDirectory();
    }

    public FileRootsResponse GetRoots()
    {
        return new FileRootsResponse
        {
            Roots = _roots.ToList(),
            UploadDir = _uploadDir
        };
    }

    public bool TryListDirectory(
        string rootId,
        string? subPath,
        out FileListResponse? response,
        out int statusCode,
        out string error)
    {
        response = null;
        if (!TryResolveSafePath(rootId, subPath, out var root, out var fullPath, out var relPath, out statusCode, out error))
        {
            return false;
        }

        if (!Directory.Exists(fullPath))
        {
            statusCode = 404;
            error = "Directory not found.";
            return false;
        }

        var rootPrefix = EnsureTrailingSeparator(Path.GetFullPath(root.Path));
        var entries = new List<FileEntryInfo>();

        try
        {
            foreach (var dirPath in Directory.EnumerateDirectories(fullPath))
            {
                try
                {
                    var info = new DirectoryInfo(dirPath);
                    if (IsEscapingReparsePoint(info, rootPrefix)) continue;

                    var entryRel = string.IsNullOrEmpty(relPath) ? info.Name : $"{relPath}/{info.Name}";
                    entries.Add(new FileEntryInfo
                    {
                        Name = info.Name,
                        IsDir = true,
                        SizeBytes = 0,
                        ModifiedAt = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                        RelPath = entryRel
                    });
                }
                catch
                {
                    // Skip unreadable entries
                }
            }

            foreach (var filePath in Directory.EnumerateFiles(fullPath))
            {
                try
                {
                    var info = new FileInfo(filePath);
                    if (IsEscapingReparsePoint(info, rootPrefix)) continue;

                    var entryRel = string.IsNullOrEmpty(relPath) ? info.Name : $"{relPath}/{info.Name}";
                    entries.Add(new FileEntryInfo
                    {
                        Name = info.Name,
                        IsDir = false,
                        SizeBytes = info.Length,
                        ModifiedAt = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                        RelPath = entryRel
                    });
                }
                catch
                {
                    // Skip unreadable entries
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            statusCode = 403;
            error = "Access denied to directory.";
            return false;
        }

        response = new FileListResponse
        {
            Root = root.Id,
            SubPath = relPath,
            Entries = entries
                .OrderByDescending(e => e.IsDir)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
        statusCode = 200;
        error = string.Empty;
        return true;
    }

    public bool TryResolveDownloadFile(
        string rootId,
        string? subPath,
        out string fullPath,
        out string fileName,
        out int statusCode,
        out string error)
    {
        fullPath = string.Empty;
        fileName = string.Empty;

        if (string.IsNullOrWhiteSpace(subPath))
        {
            statusCode = 400;
            error = "Missing 'subPath' query parameter.";
            return false;
        }

        if (!TryResolveSafePath(rootId, subPath, out _, out var resolvedPath, out _, out statusCode, out error))
        {
            return false;
        }

        if (!File.Exists(resolvedPath))
        {
            statusCode = 404;
            error = "File not found.";
            return false;
        }

        fullPath = resolvedPath;
        fileName = Path.GetFileName(resolvedPath);
        statusCode = 200;
        error = string.Empty;
        return true;
    }

    public async Task<UploadedFileInfo> SaveUploadAsync(string originalFileName, Stream content, CancellationToken ct)
    {
        EnsureUploadDirectory();

        var sanitized = SanitizeFileName(originalFileName);
        var uploadFullPrefix = EnsureTrailingSeparator(Path.GetFullPath(_uploadDir));

        string finalName = sanitized;
        string destination = Path.GetFullPath(Path.Combine(_uploadDir, finalName));

        if (!destination.StartsWith(uploadFullPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Resolved upload path escaped upload directory.");
        }

        var stem = Path.GetFileNameWithoutExtension(sanitized);
        var ext = Path.GetExtension(sanitized);
        int counter = 1;
        while (File.Exists(destination))
        {
            finalName = $"{stem} ({counter}){ext}";
            destination = Path.GetFullPath(Path.Combine(_uploadDir, finalName));
            if (!destination.StartsWith(uploadFullPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("Resolved upload path escaped upload directory.");
            }
            counter++;
        }

        try
        {
            await using var fs = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await content.CopyToAsync(fs, ct);
            await fs.FlushAsync(ct);

            var info = new FileInfo(destination);
            var relPath = $"RemoteSuite/{finalName}";
            _logger.LogInformation("Saved uploaded file: {FileName} ({Size} bytes)", finalName, info.Length);
            return new UploadedFileInfo
            {
                Name = finalName,
                SizeBytes = info.Length,
                RelPath = relPath
            };
        }
        catch
        {
            try
            {
                if (File.Exists(destination))
                {
                    File.Delete(destination);
                }
            }
            catch
            {
            }
            throw;
        }
    }

    private bool TryResolveSafePath(
        string? rootId,
        string? subPath,
        out FileRootInfo root,
        out string fullPath,
        out string normalizedRelPath,
        out int statusCode,
        out string error)
    {
        root = default!;
        fullPath = string.Empty;
        normalizedRelPath = string.Empty;

        if (string.IsNullOrWhiteSpace(rootId))
        {
            statusCode = 400;
            error = "Missing 'root' parameter.";
            return false;
        }

        var match = _roots.FirstOrDefault(r => r.Id.Equals(rootId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match == null)
        {
            statusCode = 400;
            error = $"Unknown root folder '{rootId}'.";
            return false;
        }

        root = match;
        var rootFullNoSep = Path.GetFullPath(root.Path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = EnsureTrailingSeparator(rootFullNoSep);

        if (string.IsNullOrWhiteSpace(subPath) || subPath.Trim() is "." or "/" or "\\")
        {
            fullPath = rootFullNoSep;
            normalizedRelPath = string.Empty;
            statusCode = 200;
            error = string.Empty;
            return true;
        }

        if (subPath.Contains('\0') ||
            subPath.Contains(':') ||
            subPath.StartsWith('/') ||
            subPath.StartsWith('\\') ||
            Path.IsPathRooted(subPath))
        {
            statusCode = 403;
            error = "Invalid or forbidden path.";
            return false;
        }

        var segments = subPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            if (seg == "..")
            {
                statusCode = 403;
                error = "Path traversal is forbidden.";
                return false;
            }
        }

        var cleanSegments = segments.Where(s => s != ".").ToArray();
        var combined = cleanSegments.Length == 0
            ? rootFullNoSep
            : Path.Combine(new[] { rootFullNoSep }.Concat(cleanSegments).ToArray());

        string candidate;
        try
        {
            candidate = Path.GetFullPath(combined);
        }
        catch
        {
            statusCode = 400;
            error = "Malformed path.";
            return false;
        }

        bool withinRoot = candidate.Equals(rootFullNoSep, StringComparison.OrdinalIgnoreCase) ||
                          candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
        if (!withinRoot)
        {
            statusCode = 403;
            error = "Path escapes allowed root folder.";
            return false;
        }

        // Reject symlink / reparse point chains pointing outside the root
        if (HasEscapingReparsePointInChain(candidate, rootFullNoSep, rootPrefix))
        {
            statusCode = 403;
            error = "Symlink or reparse point escapes allowed root folder.";
            return false;
        }

        fullPath = candidate;
        normalizedRelPath = string.Join("/", cleanSegments);
        statusCode = 200;
        error = string.Empty;
        return true;
    }

    private static bool HasEscapingReparsePointInChain(string candidateFullPath, string rootFullNoSep, string rootPrefix)
    {
        var current = candidateFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (!current.Equals(rootFullNoSep, StringComparison.OrdinalIgnoreCase) &&
               current.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            FileSystemInfo? info = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : File.Exists(current)
                    ? new FileInfo(current)
                    : null;

            if (info != null && IsEscapingReparsePoint(info, rootPrefix))
            {
                return true;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent.Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            current = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        return false;
    }

    private static bool IsEscapingReparsePoint(FileSystemInfo info, string rootPrefix)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
        {
            return false;
        }

        try
        {
            var resolved = info.ResolveLinkTarget(returnFinalTarget: true);
            if (resolved == null)
            {
                return true;
            }
            var targetFull = Path.GetFullPath(resolved.FullName).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootNoSep = rootPrefix.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return !targetFull.Equals(rootNoSep, StringComparison.OrdinalIgnoreCase) &&
                   !targetFull.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private void TryAddRoot(string id, string label, string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return;

        try
        {
            var full = Path.GetFullPath(rawPath);
            if (!Directory.Exists(full)) return;
            if (_roots.Any(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) return;

            _roots.Add(new FileRootInfo
            {
                Id = id,
                Label = label,
                Path = full
            });
        }
        catch
        {
        }
    }

    private void LoadExtraRoots()
    {
        var configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RemoteControlSuite",
            "files-config.json");

        if (!File.Exists(configPath)) return;

        try
        {
            var json = File.ReadAllText(configPath);
            var cfg = JsonSerializer.Deserialize<FilesConfig>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (cfg?.ExtraRoots == null) return;

            foreach (var extra in cfg.ExtraRoots)
            {
                if (string.IsNullOrWhiteSpace(extra.Id) || string.IsNullOrWhiteSpace(extra.Path)) continue;
                var cleanId = new string(extra.Id.Trim().ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
                if (string.IsNullOrEmpty(cleanId)) continue;
                var label = string.IsNullOrWhiteSpace(extra.Label) ? cleanId : extra.Label.Trim();
                TryAddRoot(cleanId, label, extra.Path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load extra file roots from {Path}", configPath);
        }
    }

    private void EnsureUploadDirectory()
    {
        try
        {
            if (!Directory.Exists(_uploadDir))
            {
                Directory.CreateDirectory(_uploadDir);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to create upload directory {Path}", _uploadDir);
        }
    }

    private static string SanitizeFileName(string? rawName)
    {
        var baseName = rawName ?? string.Empty;
        var sepIdx = Math.Max(baseName.LastIndexOf('/'), baseName.LastIndexOf('\\'));
        if (sepIdx >= 0)
        {
            baseName = baseName[(sepIdx + 1)..];
        }

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(baseName.Select(c => invalid.Contains(c) || c == ':' ? '_' : c).ToArray()).Trim().Trim('.');
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return "upload.bin";
        }

        var stem = Path.GetFileNameWithoutExtension(cleaned);
        var ext = Path.GetExtension(cleaned);
        if (ext.Length > 20) ext = ext[..20];
        if (string.IsNullOrWhiteSpace(stem)) stem = "upload";
        if (ReservedDeviceNames.Contains(stem)) stem = "_" + stem;
        if (stem.Length > 120) stem = stem[..120];

        return stem + ext;
    }

    private static string EnsureTrailingSeparator(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed + Path.DirectorySeparatorChar;
    }

    private sealed class FilesConfig
    {
        [JsonPropertyName("extraRoots")]
        public List<ExtraRootEntry>? ExtraRoots { get; set; }
    }

    private sealed class ExtraRootEntry
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("label")]
        public string? Label { get; set; }

        [JsonPropertyName("path")]
        public string? Path { get; set; }
    }
}
