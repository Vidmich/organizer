using System.Text;

namespace Organizer.Core.Storage;

/// <summary>Crash-safe text writes: content goes to a sibling <c>.tmp</c> file which is then moved over the target.</summary>
internal static class AtomicFile
{
    /// <summary>UTF-8 without BOM, matching what <see cref="Markdown.FrontMatterSerializer"/> expects.</summary>
    public static readonly Encoding Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Extension used for in-flight temp files; watchers should ignore it.</summary>
    public const string TempExtension = ".tmp";

    public static async Task WriteAllTextAsync(string path, string text, CancellationToken ct = default)
    {
        string tmp = $"{path}.{Guid.NewGuid():N}{TempExtension}";
        try
        {
            await using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            await using (var writer = new StreamWriter(stream, Encoding))
            {
                await writer.WriteAsync(text.AsMemory(), ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
