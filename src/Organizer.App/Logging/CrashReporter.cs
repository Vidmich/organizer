using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Organizer.App.Logging;

/// <summary>
/// Leaves evidence of crashes the managed handlers never see (a XAML fail-fast, heap corruption,
/// a kill): a marker file for the running instance, checked at the next start, which then copies
/// Windows' own record of the fault (the "Application Error" event: module, exception code) into
/// our log; memory figures with every unhandled exception and at intervals, so a leak shows as a
/// trend in the log of a long run.
/// </summary>
public sealed class CrashReporter : IDisposable
{
    public const string MarkerFileName = "running";

    private static readonly TimeSpan MemoryInterval = TimeSpan.FromMinutes(30);

    private readonly ILogger _logger;
    private readonly string _markerPath;
    private Timer? _timer;

    public CrashReporter(ILogger<CrashReporter> logger)
        : this(logger, FileLoggerProvider.DefaultDirectory)
    {
    }

    public CrashReporter(ILogger logger, string directory)
    {
        _logger = logger;
        _markerPath = Path.Combine(directory, MarkerFileName);
    }

    /// <summary>At start: reports a previous run that did not exit cleanly, then marks this one as running.</summary>
    public void Start()
    {
        try
        {
            if (File.Exists(_markerPath))
            {
                string started = File.ReadAllText(_markerPath).Trim();
                _logger.LogWarning("The previous run (started {Started}) did not exit cleanly; a crash dump may be in %LOCALAPPDATA%\\CrashDumps", started);
                _ = Task.Run(() => ReportLastFault(started));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_markerPath)!);
            File.WriteAllText(_markerPath, DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not write the running marker");
        }

        _timer = new Timer(_ => LogMemory("periodic"), null, MemoryInterval, MemoryInterval);
    }

    /// <summary>At an orderly exit: the next start has nothing to report.</summary>
    public void MarkCleanExit()
    {
        _timer?.Dispose();
        _timer = null;
        try
        {
            File.Delete(_markerPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not delete the running marker");
        }
    }

    /// <summary>Writes the process' memory figures to the log.</summary>
    public void LogMemory(string reason) => _logger.LogInformation("Memory ({Reason}): {Figures}", reason, MemoryFigures());

    /// <summary>"working set 210 MB, private 260 MB, managed heap 45 MB, 1234 handles, 31 threads, 12 gen2 collections".</summary>
    public static string MemoryFigures()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return string.Create(CultureInfo.InvariantCulture,
                $"working set {Mb(process.WorkingSet64)} MB, private {Mb(process.PrivateMemorySize64)} MB, managed heap {Mb(GC.GetTotalMemory(forceFullCollection: false))} MB, "
                + $"{process.HandleCount} handles, {process.Threads.Count} threads, {GC.CollectionCount(2)} gen2 collections");
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
        {
            return $"managed heap {Mb(GC.GetTotalMemory(forceFullCollection: false))} MB";
        }

        static long Mb(long bytes) => bytes / (1024 * 1024);
    }

    /// <summary>
    /// Asks the Windows event log for the newest "Application Error" event of Organizer.exe after
    /// <paramref name="previousStart"/> and logs its fault data. Best effort: a missing tool, a
    /// slow query or an unreadable answer only leaves the warning that was already written.
    /// </summary>
    private void ReportLastFault(string previousStart)
    {
        try
        {
            DateTimeOffset.TryParse(previousStart, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset since);
            string? text = RunWevtutil();
            if (text is null)
            {
                return;
            }

            foreach (string block in text.Split("Event[", StringSplitOptions.RemoveEmptyEntries))
            {
                if (!block.Contains("Organizer.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string date = Field(block, "Date:");
                if (DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at) && at < since)
                {
                    return; // older than the previous run: not its crash (events are newest first)
                }

                _logger.LogWarning("Windows recorded a crash of Organizer.exe at {At}: {Module}, {Code}, {Offset}",
                    date, Field(block, "Faulting module name:"), Field(block, "Exception code:"), Field(block, "Fault offset:"));
                return;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the event log");
        }
    }

    private static string? RunWevtutil()
    {
        var info = new ProcessStartInfo("wevtutil.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        info.ArgumentList.Add("qe");
        info.ArgumentList.Add("Application");
        info.ArgumentList.Add("/q:*[System[Provider[@Name='Application Error']]]");
        info.ArgumentList.Add("/c:20");
        info.ArgumentList.Add("/rd:true");
        info.ArgumentList.Add("/f:text");
        using Process? process = Process.Start(info);
        if (process is null)
        {
            return null;
        }

        string output = process.StandardOutput.ReadToEnd();
        return process.WaitForExit(10_000) && process.ExitCode == 0 ? output : null;
    }

    /// <summary>The rest of the first line of <paramref name="block"/> that starts with <paramref name="label"/> (after trimming), or "?".</summary>
    private static string Field(string block, string label)
    {
        foreach (string raw in block.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith(label, StringComparison.OrdinalIgnoreCase))
            {
                return line[label.Length..].Trim();
            }
        }

        return "?";
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
