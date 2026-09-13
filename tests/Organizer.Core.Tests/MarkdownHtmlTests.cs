using Organizer.Core.Markdown;

namespace Organizer.Core.Tests;

public class MarkdownHtmlTests
{
    [Fact]
    public void Empty_body_renders_nothing()
    {
        MarkdownHtml.Render(null).Should().BeEmpty();
        MarkdownHtml.Render("   \n").Should().BeEmpty();
    }

    [Fact]
    public void Renders_headings_lists_and_code_blocks()
    {
        string html = MarkdownHtml.Render("# Title\n\n- one\n- two\n\n```cs\nvar x = 1;\n```\n");

        html.Should().Contain("<h1 id=\"title\" data-line=\"0\" data-line-end=\"0\">Title</h1>");
        html.Should().Contain("<ul data-line=\"2\" data-line-end=\"3\">");
        html.Should().Contain("<li data-line=\"2\" data-line-end=\"2\"><span data-line=\"2\" data-line-end=\"2\">one</span></li>");
        html.Should().Contain("<li data-line=\"3\" data-line-end=\"3\"><span data-line=\"3\" data-line-end=\"3\">two</span></li>");
        html.Should().Contain("<pre><code class=\"language-cs\" data-line=\"5\" data-line-end=\"7\">var x = 1;");
    }

    [Fact]
    public void Blocks_carry_their_source_lines()
    {
        string html = MarkdownHtml.Render("Para\nmore\n\nSetext\n===\n\n> quote\n\n- a\n  - b\n\ntext\n\n- loose\n\n- list\n\n---\n");

        html.Should().Contain("<p data-line=\"0\" data-line-end=\"1\">Para\nmore</p>");
        html.Should().Contain("<h1 id=\"setext\" data-line=\"3\" data-line-end=\"4\">Setext</h1>", "a setext heading starts at its text, not at the underline");
        html.Should().Contain("<blockquote data-line=\"6\" data-line-end=\"6\">\n<p data-line=\"6\" data-line-end=\"6\">quote</p>");
        html.Should().Contain("<li data-line=\"8\" data-line-end=\"9\"><span data-line=\"8\" data-line-end=\"8\">a</span>\n<ul data-line=\"9\" data-line-end=\"9\">", "the span covers the item's own line only");
        html.Should().Contain("<li data-line=\"13\" data-line-end=\"13\"><p data-line=\"13\" data-line-end=\"13\">loose</p>", "loose items keep their paragraph");
        html.Should().Contain("<hr data-line=\"17\" data-line-end=\"17\" />");
    }

    [Fact]
    public void Table_rows_and_cells_are_not_marked()
    {
        string html = MarkdownHtml.Render("| a | b |\n|---|---|\n| 1 | 2 |\n");

        html.Should().Contain("<table data-line=\"0\" data-line-end=\"2\">");
        html.Should().Contain("<th>a</th>").And.Contain("<td>2</td>").And.Contain("<tr>");
    }

    [Fact]
    public void Renders_pipe_tables()
    {
        string html = MarkdownHtml.Render("| a | b |\n|---|---|\n| 1 | 2 |\n");

        html.Should().Contain("<table").And.Contain("<th>a</th>").And.Contain("<td>2</td>");
    }

    [Fact]
    public void Renders_task_list_checkboxes()
    {
        string html = MarkdownHtml.Render("- [ ] open\n- [x] done\n");

        html.Should().Contain("type=\"checkbox\"");
        html.Should().Contain("checked");
    }

    [Fact]
    public void Renders_links_and_relative_images()
    {
        string html = MarkdownHtml.Render("[docs](https://example.com) and ![shot](img/a.png)");

        html.Should().Contain("<a href=\"https://example.com\">docs</a>");
        html.Should().Contain("<img src=\"img/a.png\" alt=\"shot\"");
    }

    [Fact]
    public void Raw_html_is_escaped()
    {
        string html = MarkdownHtml.Render("<script>alert(1)</script>\n\ntext <b>bold</b>");

        html.Should().NotContain("<script>");
        html.Should().Contain("&lt;script&gt;");
        html.Should().Contain("&lt;b&gt;bold&lt;/b&gt;");
    }

    [Fact]
    public void Windows_line_endings_render_like_unix_ones()
    {
        MarkdownHtml.Render("a\r\n\r\nb\r\n").Should().Be(MarkdownHtml.Render("a\n\nb\n"));
    }
}
