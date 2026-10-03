namespace Organizer.Core.Markdown;

/// <summary>
/// A Markdown file split into YAML front matter and body.
/// <para>
/// After <see cref="FrontMatterSerializer.Parse"/> the front-matter values are <see cref="string"/>,
/// <see cref="IList{T}"/> of object, <see cref="IDictionary{TKey,TValue}"/> of string/object, or null.
/// Before <see cref="FrontMatterSerializer.Write"/> they may also be typed CLR values
/// (int, bool, <see cref="DateOnly"/>, <see cref="DateTimeOffset"/>, enums, string collections).
/// </para>
/// </summary>
public sealed class MarkdownDocument
{
    /// <summary>Front-matter keys in file order.</summary>
    public OrderedDictionary<string, object?> FrontMatter { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Body text with <c>\n</c> line endings. Does not include the blank line that separates
    /// it from the front matter; the writer always emits exactly one.
    /// </summary>
    public string Body { get; set; } = "";

    /// <summary>Line ending detected in the source file (<c>"\n"</c> or <c>"\r\n"</c>). Used on write.</summary>
    public string LineEnding { get; set; } = "\n";

    /// <summary>True if the source text contained a front-matter block, even an empty one.</summary>
    public bool HasFrontMatter { get; set; }

    /// <summary>
    /// Lines of the source file (1-based) whose unquoted value broke the YAML and was read as a
    /// quoted string instead (see <see cref="FrontMatterSerializer.Parse"/>); empty for a valid file.
    /// </summary>
    public List<int> QuotedLines { get; } = [];

    public string? GetString(string key) =>
        FrontMatter.TryGetValue(key, out object? v) ? v?.ToString() : null;
}
