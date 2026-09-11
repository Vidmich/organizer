using Organizer.Core.Storage;

namespace Organizer.Mcp.Tests;

/// <summary>A unique temp root for server tests, removed on dispose (same helper as in the Core tests).</summary>
public sealed class TempDataFolder : IDisposable
{
    public TempDataFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OrganizerMcpTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>Store over this folder that deletes permanently instead of using the Recycle Bin.</summary>
    public FileOrganizerStore NewStore() => new(Path, deleter: PermanentFileDeleter.Instance);

    public string Sub(params string[] segments) => System.IO.Path.Combine([Path, .. segments]);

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
