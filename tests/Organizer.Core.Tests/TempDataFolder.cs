using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

/// <summary>A unique temp root for storage tests, removed on dispose.</summary>
public sealed class TempDataFolder : IDisposable
{
    public TempDataFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OrganizerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>Store over this folder that deletes permanently instead of using the Recycle Bin.</summary>
    public FileOrganizerStore NewStore(TimeProvider? time = null, Microsoft.Extensions.Logging.ILogger<FileOrganizerStore>? logger = null) =>
        new(Path, deleter: PermanentFileDeleter.Instance, timeProvider: time, logger: logger);

    public string Sub(params string[] segments) => System.IO.Path.Combine([Path, .. segments]);

    public void WriteFile(string relativePath, string content)
    {
        string full = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    /// <summary>
    /// Makes <paramref name="name"/> a project folder: one with a <c>_project.md</c>, which the
    /// registry (<see cref="ProjectRegistry"/>) takes in when it is built from the folders.
    /// </summary>
    public void WriteProject(string name) => WriteFile($"{name}/_project.md", "---\ncreated: 2026-01-01T00:00:00+00:00\n---\n");

    public string ReadFile(string relativePath) => File.ReadAllText(System.IO.Path.Combine(Path, relativePath));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Deterministic clock for tests.</summary>
public sealed class TestTimeProvider : TimeProvider
{
    public TestTimeProvider(DateTimeOffset start)
    {
        Now = start;
    }

    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan by) => Now += by;
}
