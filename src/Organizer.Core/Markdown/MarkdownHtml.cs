using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;

namespace Organizer.Core.Markdown;

/// <summary>
/// Renders an item body to an HTML fragment for the editor preview. CommonMark plus the usual
/// GitHub-style extras (pipe tables, task lists, strikethrough, auto-links, footnotes, heading
/// ids). Raw HTML in the source is escaped rather than passed through, so a note can never inject
/// script into the preview.
/// <para>
/// Every block element carries the source lines it was rendered from (<c>data-line</c> and
/// <c>data-line-end</c>, 0-based, inclusive) so the hybrid editor can swap a block for its raw
/// Markdown in place. Paragraphs of tight list items, which have no <c>&lt;p&gt;</c>, get a
/// <c>&lt;span&gt;</c> for the same purpose. Tables are one block: their rows and cells are unmarked.
/// </para>
/// </summary>
public static class MarkdownHtml
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .UsePreciseSourceLocation()
        .Build();

    /// <summary>Converts <paramref name="markdown"/> (any line endings) to an HTML fragment without a surrounding document.</summary>
    public static string Render(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return "";
        }

        string source = markdown.ReplaceLineEndings("\n");
        Markdig.Syntax.MarkdownDocument document = Markdig.Markdown.Parse(source, Pipeline);
        StampLines(document, source);

        var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.ObjectRenderers.Replace<ParagraphRenderer>(new LineParagraphRenderer());
        renderer.Render(document);
        return writer.ToString();
    }

    private static void StampLines(Markdig.Syntax.MarkdownDocument document, string source)
    {
        var lineStarts = new List<int> { 0 };
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] == '\n')
            {
                lineStarts.Add(i + 1);
            }
        }

        foreach (Block block in document.Descendants<Block>())
        {
            if (block.Span.End < block.Span.Start || block.Span.Start < 0 || !IsMarked(block))
            {
                continue;
            }

            // Spans, not Block.Line: a setext heading's Line is its underline, its span starts at the text.
            HtmlAttributes attributes = block.GetAttributes();
            attributes.AddProperty("data-line", LineOf(lineStarts, block.Span.Start).ToString());
            attributes.AddProperty("data-line-end", LineOf(lineStarts, block.Span.End).ToString());
        }
    }

    private static bool IsMarked(Block block)
    {
        if (block is LinkReferenceDefinition or LinkReferenceDefinitionGroup or TableRow or TableCell)
        {
            return false;
        }

        for (ContainerBlock? parent = block.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is Table)
            {
                return false;
            }
        }

        return true;
    }

    private static int LineOf(List<int> lineStarts, int position)
    {
        int index = lineStarts.BinarySearch(position);
        return index >= 0 ? index : ~index - 1;
    }

    /// <summary>Wraps the text of a tight list item in a span carrying the paragraph's line attributes.</summary>
    private sealed class LineParagraphRenderer : ParagraphRenderer
    {
        protected override void Write(HtmlRenderer renderer, ParagraphBlock obj)
        {
            if (!renderer.ImplicitParagraph || !renderer.EnableHtmlForBlock || obj.TryGetAttributes() is null)
            {
                base.Write(renderer, obj);
                return;
            }

            renderer.Write("<span");
            renderer.WriteAttributes(obj);
            renderer.Write('>');
            renderer.WriteLeafInline(obj);
            renderer.Write("</span>");
        }
    }
}
