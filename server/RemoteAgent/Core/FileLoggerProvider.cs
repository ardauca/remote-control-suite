using System.Text;
using Microsoft.Extensions.Logging;

namespace RemoteAgent.Core;

public sealed class FileLoggerProvider : ILoggerProvider
{
    private const int RetentionDays = 7;

    private readonly object _writeLock = new();
    private readonly string _logDir;
    private StreamWriter? _writer;
    private string _currentDateStamp = string.Empty;
    private bool _disposed;

    public FileLoggerProvider(string? logDirectory = null)
    {
        _logDir = string.IsNullOrWhiteSpace(logDirectory) ? GetLogDirectory() : logDirectory;
        try
        {
            Directory.CreateDirectory(_logDir);
            PruneOldLogs();
        }
        catch
        {
            // Logging must never crash host startup
        }
    }

    public static string GetLogDirectory()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RemoteControlSuite",
                "logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch
        {
            var fallback = Path.Combine(AppContext.BaseDirectory, "logs");
            try
            {
                Directory.CreateDirectory(fallback);
            }
            catch
            {
                // Best effort only
            }
            return fallback;
        }
    }

    public static string? WriteCrashLog(Exception ex)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var fileName = $"crash-{stamp}.log";
        var candidates = new[]
        {
            Path.Combine(GetLogDirectory(), fileName),
            Path.Combine(AppContext.BaseDirectory, fileName)
        };

        foreach (var path in candidates)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(path, ex.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                return path;
            }
            catch
            {
                // Try next fallback location
            }
        }

        return null;
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new FileLogger(this, categoryName);
    }

    internal void WriteEntry(LogLevel level, string categoryName, string message, Exception? exception)
    {
        if (_disposed)
        {
            return;
        }

        var now = DateTime.Now;
        var dateStamp = now.ToString("yyyyMMdd");
        var levelTag = level switch
        {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "LOG"
        };

        var sb = new StringBuilder(256);
        sb.Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
          .Append(" [")
          .Append(levelTag)
          .Append("] ")
          .Append(categoryName)
          .Append(": ")
          .Append(message);

        if (exception != null)
        {
            sb.AppendLine();
            sb.Append(exception);
        }

        var line = sb.ToString();

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                EnsureWriter(dateStamp);
                _writer?.WriteLine(line);
                _writer?.Flush();
            }
            catch
            {
                // Never propagate log I/O failures into host code
            }
        }
    }

    private void EnsureWriter(string dateStamp)
    {
        if (_writer != null && string.Equals(_currentDateStamp, dateStamp, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            _writer?.Dispose();
        }
        catch
        {
            // Ignore close failures
        }
        _writer = null;

        Directory.CreateDirectory(_logDir);
        var logPath = Path.Combine(_logDir, $"agent-{dateStamp}.log");
        var stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true
        };
        _currentDateStamp = dateStamp;
    }

    private void PruneOldLogs()
    {
        var cutoffUtc = DateTime.UtcNow.AddDays(-RetentionDays);
        foreach (var file in Directory.EnumerateFiles(_logDir, "agent-*.log"))
        {
            try
            {
                var info = new FileInfo(file);
                if (info.LastWriteTimeUtc < cutoffUtc)
                {
                    info.Delete();
                }
            }
            catch
            {
                // Skip locked or unreadable files
            }
        }
    }

    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            try
            {
                _writer?.Dispose();
            }
            catch
            {
                // Ignore dispose errors
            }
            _writer = null;
        }
    }

    private sealed class FileLogger : ILogger
    {
        private readonly FileLoggerProvider _provider;
        private readonly string _categoryName;

        public FileLogger(FileLoggerProvider provider, string categoryName)
        {
            _provider = provider;
            _categoryName = categoryName;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            if (string.IsNullOrEmpty(message) && exception == null)
            {
                return;
            }

            _provider.WriteEntry(logLevel, _categoryName, message, exception);
        }
    }
}
