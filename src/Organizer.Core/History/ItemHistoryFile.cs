using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Organizer.Core.Model;

namespace Organizer.Core.History;

/// <summary>
/// The history of one item: <c>&lt;list&gt;/.history/0012.jsonl</c>, one JSON object per line,
/// oldest first. Lines are only ever appended, except that the last one is replaced when a quick
/// follow-up save is merged into it, so a save reads and writes just the end of the file. The dot
/// folder is skipped by loading and by the folder watcher: nothing here is read at startup, only
/// when someone asks for an item's history. A line that cannot be read (cut off by a crash) is
/// skipped.
/// </summary>
public static class ItemHistoryFile
{
    public const string FolderName = ".history";

    public const string Extension = ".jsonl";

    /// <summary><c>&lt;list folder&gt;/.history/0012.jsonl</c>.</summary>
    public static string PathFor(string listPath, int id) =>
        Path.Combine(listPath, FolderName, id.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + Extension);

    /// <summary>Every readable entry, oldest first; empty when there is no file.</summary>
    public static async Task<IReadOnlyList<HistoryEntry>> ReadAllAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var entries = new List<HistoryEntry>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (Parse(line) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>The last entry and the position its line starts at, or null when there is none to read.</summary>
    public static (HistoryEntry Entry, long Offset)? ReadLast(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long end = stream.Length;
        while (end > 0)
        {
            long start = LineStart(stream, end);
            byte[] bytes = new byte[end - start];
            stream.Position = start;
            stream.ReadExactly(bytes);
            if (Parse(Encoding.UTF8.GetString(bytes)) is { } entry)
            {
                return (entry, start);
            }

            end = start; // an unreadable last line: try the one before it
        }

        return null;
    }

    /// <summary>Adds <paramref name="entry"/> at the end, or in place of everything from <paramref name="replaceFrom"/> on.</summary>
    public static async Task WriteAsync(string path, HistoryEntry entry, long? replaceFrom = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] line = Encoding.UTF8.GetBytes(Format(entry) + "\n");
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.Asynchronous);
        if (replaceFrom is { } from && from <= stream.Length)
        {
            stream.SetLength(from);
        }
        else if (stream.Length > 0 && !EndsWithNewLine(stream))
        {
            stream.Position = stream.Length;
            stream.WriteByte((byte)'\n'); // a line cut off by a crash stays a line of its own
        }

        stream.Position = stream.Length;
        await stream.WriteAsync(line, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Moves a history along with its item (to another list or number); a file already at the target is replaced.</summary>
    public static void Move(string from, string to)
    {
        if (!File.Exists(from) || from.Equals(to, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to, overwrite: true);
    }

    internal static string Format(HistoryEntry entry) => JsonSerializer.Serialize(
        new HistoryLine
        {
            At = entry.At,
            Source = EnumNames.ToName(entry.Source),
            Kind = EnumNames.ToName(entry.Kind),
            Type = EnumNames.ToName(entry.Type),
            Changes = entry.Changes.Count == 0 ? null : entry.Changes.Select(c => new HistoryChangeLine { Field = c.Field, From = c.From, To = c.To }).ToList(),
            Body = entry.BodyChanged,
            Text = entry.Text,
        },
        HistoryJsonContext.Default.HistoryLine);

    internal static HistoryEntry? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            HistoryLine? dto = JsonSerializer.Deserialize(line, HistoryJsonContext.Default.HistoryLine);
            if (dto?.Text is null || !EnumNames.TryParse(dto.Type, out ListType type))
            {
                return null;
            }

            return new HistoryEntry(
                dto.At,
                EnumNames.TryParse(dto.Source, out HistorySource source) ? source : HistorySource.Unknown,
                EnumNames.TryParse(dto.Kind, out HistoryKind kind) ? kind : HistoryKind.Edited,
                type,
                dto.Changes?.Where(c => c.Field is not null).Select(c => new FieldChange(c.Field!, c.From, c.To)).ToList() ?? [],
                dto.Body,
                dto.Text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Where the line that ends at <paramref name="end"/> starts (just after the newline before it).</summary>
    private static long LineStart(FileStream stream, long end)
    {
        long pos = end;
        if (pos > 0 && ByteAt(stream, pos - 1) == '\n')
        {
            pos--; // the line's own newline
        }

        byte[] buffer = new byte[8192];
        while (pos > 0)
        {
            int count = (int)Math.Min(buffer.Length, pos);
            stream.Position = pos - count;
            stream.ReadExactly(buffer, 0, count);
            int index = Array.LastIndexOf(buffer, (byte)'\n', count - 1, count);
            if (index >= 0)
            {
                return pos - count + index + 1;
            }

            pos -= count;
        }

        return 0;
    }

    private static int ByteAt(FileStream stream, long position)
    {
        stream.Position = position;
        return stream.ReadByte();
    }

    private static bool EndsWithNewLine(FileStream stream) => stream.Length == 0 || ByteAt(stream, stream.Length - 1) == '\n';
}

/// <summary>One line of a history file.</summary>
internal sealed class HistoryLine
{
    public DateTimeOffset At { get; set; }

    public string? Source { get; set; }

    public string? Kind { get; set; }

    public string? Type { get; set; }

    public List<HistoryChangeLine>? Changes { get; set; }

    /// <summary>True when the body changed.</summary>
    public bool Body { get; set; }

    /// <summary>The whole item file of this version.</summary>
    public string? Text { get; set; }
}

internal sealed class HistoryChangeLine
{
    public string? Field { get; set; }

    public string? From { get; set; }

    public string? To { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(HistoryLine))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext
{
}
