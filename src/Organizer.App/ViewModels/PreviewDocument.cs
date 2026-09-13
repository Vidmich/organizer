namespace Organizer.App.ViewModels;

/// <summary>What the preview shows: the rendered fragment and the Markdown it came from, so the hybrid editor can put raw lines in place of blocks.</summary>
/// <param name="Html">Fragment from <c>MarkdownHtml.Render</c>.</param>
/// <param name="Source">The body with <c>\n</c> line breaks, exactly what <paramref name="Html"/> was rendered from.</param>
/// <param name="FromEditor">True when the body change came from the hybrid editor itself (an echo of its own keystrokes rather than a change from elsewhere).</param>
public sealed record PreviewDocument(string Html, string Source, bool FromEditor)
{
    private static long _next;

    public static PreviewDocument Empty { get; } = new("", "", false);

    /// <summary>
    /// Makes every render distinct: the page skips renders that arrive while a block is being
    /// edited and needs the one after the commit even when it looks like the previous one.
    /// </summary>
    public long Version { get; } = Interlocked.Increment(ref _next);
}
