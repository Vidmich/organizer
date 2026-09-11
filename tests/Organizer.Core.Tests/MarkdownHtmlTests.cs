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

        html.Should().Contain("<h1 id=\"title\">Title</h1>");
        html.Should().Contain("<ul>").And.Contain("<li>one</li>").And.Contain("<li>two</li>");
        html.Should().Contain("<pre><code class=\"language-cs\">var x = 1;");
    }

    [Fact]
    public void Renders_pipe_tables()
    {
        string html = MarkdownHtml.Render("| a | b |\n|---|---|\n| 1 | 2 |\n");

        html.Should().Contain("<table>").And.Contain("<th>a</th>").And.Contain("<td>2</td>");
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
