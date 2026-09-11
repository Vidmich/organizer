using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Organizer.App.Logging;

/// <summary>
/// Minimal rolling file logger: one <c>organizer-yyyyMMdd.log</c> per day under
/// <c>%LOCALAPPDATA%\Organizer\logs</c>, oldest files pruned. Writes are synchronous and
/// serialized; a logging failure never surfaces to the caller.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public const string FilePrefix = "organizer-";
    public const string FileExtension = ".log";

    private readonly Lock _lock = new();
    private readonly int _keepFiles;
    private StreamWriter? _writer;
    private DateOnly _writerDate;
    private bool _disposed;

    public FileLoggerProvider(string? directory = null, LogLevel minimumLevel = LogLevel.Information, int keepFiles = 7)
    {
        Directory = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : Path.GetFullPath(directory);
        MinimumLevel = minimumLevel;
        _keepFiles = Math.Max(1, keepFiles);
    }

    /// <summary><c>%LOCALAPPDATA%\Organizer\logs</c>.</summary>
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Organizer", "logs");

    public string Directory { get; }

    public LogLevel MinimumLevel { get; }

    /// <summary>Path of today's log file.</summary>
    public string CurrentFilePath => FilePathFor(DateOnly.FromDateTime(DateTime.Now));

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }

    private string FilePathFor(DateOnly date) =>
        Path.Combine(Directory, FilePrefix + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + FileExtension);

    private void Write(string line)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                StreamWriter writer = GetWriter(DateOnly.FromDateTime(DateTime.Now));
                writer.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never take the app down; drop the line and retry with a fresh writer next time.
                _writer?.Dispose();
                _writer = null;
            }
        }
    }

    private StreamWriter GetWriter(DateOnly today)
    {
        if (_writer is not null && _writerDate == today)
        {
            return _writer;
        }

        _writer?.Dispose();
        _writer = null;
        System.IO.Directory.CreateDirectory(Directory);
        var stream = new FileStream(FilePathFor(today), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        _writerDate = today;
        Prune();
        return _writer;
    }

    private void Prune()
    {
        try
        {
            var files = System.IO.Directory.GetFiles(Directory, FilePrefix + "*" + FileExtension)
                .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .Skip(_keepFiles);
            foreach (string file in files)
            {
                File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort.
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= provider.MinimumLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var sb = new StringBuilder(160);
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
              .Append(" [").Append(Abbreviate(logLevel)).Append("] ")
              .Append(category).Append(": ")
              .Append(formatter(state, exception));
            if (exception is not null)
            {
                sb.AppendLine().Append(exception);
            }

            provider.Write(sb.ToString());
        }

        private static string Abbreviate(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "???",
        };
    }
}
