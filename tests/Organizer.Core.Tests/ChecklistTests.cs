using Organizer.Core.Markdown;

namespace Organizer.Core.Tests;

public sealed class ChecklistTests
{
    [Fact]
    public void Parses_task_list_items_of_every_marker_and_nesting()
    {
        const string body = "# Plan\n\n- [ ] first\n* [x] second  \n+ [X] third\n1. [ ] fourth\n2) [x] fifth\n  - [ ] nested\n\ttab nested? no marker\n- [ ]\n- [ ]no space\n-[ ] no gap\n- [y] not a box\nplain\n";

        Checklist.Parse(body).Should().Equal(
            new ChecklistItem(2, false, "first"),
            new ChecklistItem(3, true, "second"),
            new ChecklistItem(4, true, "third"),
            new ChecklistItem(5, false, "fourth"),
            new ChecklistItem(6, true, "fifth"),
            new ChecklistItem(7, false, "nested"));
    }

    [Fact]
    public void Skips_fenced_code_blocks()
    {
        const string body = "- [ ] real\n```md\n- [ ] in code\n```\n~~~\n- [x] tilde code\n~~~\n- [x] real too\n````\n```\n- [ ] still in the long fence\n````\n- [ ] last";

        Checklist.Parse(body).Select(i => i.Text).Should().Equal("real", "real too", "last");
    }

    [Fact]
    public void Empty_body_has_no_items()
    {
        Checklist.Parse("").Should().BeEmpty();
        Checklist.Parse("just text\n\n- bullet\n").Should().BeEmpty();
    }

    [Fact]
    public void SetDone_rewrites_only_the_box_of_that_line()
    {
        const string body = "intro\n- [ ] a\n  * [X] b\nend";

        Checklist.SetDone(body, 1, true).Should().Be("intro\n- [x] a\n  * [X] b\nend");
        Checklist.SetDone(body, 2, false).Should().Be("intro\n- [ ] a\n  * [ ] b\nend");
        Checklist.SetDone(body, 2, true).Should().Be(body, "already done keeps its capital X");
        Checklist.SetDone(body, 0, true).Should().Be(body, "not an item");
        Checklist.SetDone(body, 9, true).Should().Be(body, "no such line");
        Checklist.SetDone(body, -1, true).Should().Be(body);
    }
}
