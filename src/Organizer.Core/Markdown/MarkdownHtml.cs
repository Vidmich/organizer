using Markdig;

namespace Organizer.Core.Markdown;

/// <summary>
/// Renders an item body to an HTML fragment for the editor preview. CommonMark plus the usual
/// GitHub-style extras (pipe tables, task lists, strikethrough, auto-links, footnotes, heading
/// ids). Raw HTML in the source is escaped rather than passed through, so a note can never inject
/// script into the preview.
/// </summary>
public static class MarkdownHtml
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    /// <summary>Converts <paramref name="markdown"/> (any line endings) to an HTML fragment without a surrounding document.</summary>
    public static string Render(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return "";
        }

        return Markdig.Markdown.ToHtml(markdown.ReplaceLineEndings("\n"), Pipeline);
    }
}
