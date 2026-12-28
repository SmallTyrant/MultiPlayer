using System.Text;
using MultiPlayer.Core.Abstractions;

namespace MultiPlayer.Core.Services;

public sealed class RollingFileLogger : IAppLogger
{
    private const long MaxFileBytes = 5 * 1024 * 1024; // 5 MB per file
    private const int MaxRetainedFiles = 7;

    private readonly string _logDirectory;
    private readonly Lock _sync = new();
    private StreamWriter? _writer;
    private string _currentLogPath = string.Empty;
    private bool _disposed;

    public RollingFileLogger(string logDirectory)
    {
        _logDirectory = logDirectory;
        Directory.CreateDirectory(_logDirectory);
        RotateIfNeeded();
    }

    public void Info(string category, string message) => Write("INFO", category, message, null);
    public void Warn(string category, string message) => Write("WARN", category, message, null);
    public void Error(string category, string message, Exception? exception = null) => Write("ERROR", category, message, exception);

    private void Write(string level, string category, string message, Exception? ex)
    {
        lock (_sync)
        {
            if (_disposed) return;

            try
            {
                RotateIfNeeded();
                string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                _writer?.WriteLine($"[{ts}] [{level}] [{category}] {message}");
                if (ex is not null)
                {
                    _writer?.WriteLine(ex.ToString());
                }

                _writer?.Flush();
            }
            catch
            {
                // Logging must never crash the media player.
            }
        }
    }

    private void RotateIfNeeded()
    {
        string dateStamp = DateTime.Now.ToString("yyyyMMdd");
        string desiredPath = Path.Combine(_logDirectory, $"multiplayer-{dateStamp}.log");

        bool needsNewWriter = _writer is null || !string.Equals(_currentLogPath, desiredPath, StringComparison.OrdinalIgnoreCase);

        if (!needsNewWriter && File.Exists(_currentLogPath))
        {
            var info = new FileInfo(_currentLogPath);
            if (info.Length >= MaxFileBytes)
            {
                _writer?.Dispose();
                _writer = null;
                string rolledPath = Path.Combine(_logDirectory, $"multiplayer-{dateStamp}-{DateTime.Now:HHmmss}.log");
                File.Move(_currentLogPath, rolledPath, overwrite: true);
                needsNewWriter = true;
                PruneOldLogs();
            }
        }

        if (needsNewWriter)
        {
            _writer?.Dispose();
            _currentLogPath = desiredPath;
            var stream = new FileStream(_currentLogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = false };
            PruneOldLogs();
        }
    }

    private void PruneOldLogs()
    {
        try
        {
            var files = Directory.GetFiles(_logDirectory, "multiplayer-*.log")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(MaxRetainedFiles);

            foreach (var f in files)
            {
                f.Delete();
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }
}
