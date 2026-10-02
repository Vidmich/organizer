using Organizer.Core.Model;

namespace Organizer.Presentation.Tests;

public class ItemOrderTests
{
    private static readonly Note A = new() { Id = 1, Title = "A" }, B = new() { Id = 2, Title = "B" }, C = new() { Id = 3, Title = "C" },
        D = new() { Id = 4, Title = "D" }, E = new() { Id = 5, Title = "E" };

    private static readonly Note[] All = [A, B, C, D, E];

    [Fact]
    public void Ordered_sorts_by_order_then_id()
    {
        var list = new ItemList(new Project("P", @"C:\P"), "N", ListType.Notes, @"C:\P\N");
        list.Items.Add(new Note { Id = 3, Order = 10 });
        list.Items.Add(new Note { Id = 1, Order = 20 });
        list.Items.Add(new Note { Id = 2, Order = 10 });

        ItemOrder.Ordered(list).Select(i => i.Id).Should().Equal(2, 3, 1);
    }

    [Fact]
    public void Moving_items_before_or_after_an_anchor_keeps_their_relative_order()
    {
        ItemOrder.Arrange(All, [D, B], A, after: false).Should().Equal(B, D, A, C, E);
        ItemOrder.Arrange(All, [D, B], E, after: true).Should().Equal(A, C, E, B, D);
        ItemOrder.Arrange(All, [A], null, after: false).Should().Equal(new Item[] { B, C, D, E, A }, "no anchor appends");
    }

    [Fact]
    public void An_anchor_inside_the_selection_uses_the_nearest_item_outside_it()
    {
        // Looking up from C past the selection finds A: the block goes before A.
        ItemOrder.Arrange(All, [B, C], C, after: false).Should().Equal(new Item[] { B, C, A, D, E }, "before the nearest unselected item above");
        ItemOrder.Arrange(All, [B, C], B, after: true).Should().Equal(new Item[] { A, D, B, C, E }, "after the nearest unselected item below");
        ItemOrder.Arrange(All, [A, B], A, after: false).Should().Equal(new Item[] { A, B, C, D, E }, "nothing before: the start");
        ItemOrder.Arrange(All, [D, E], E, after: true).Should().Equal(new Item[] { A, B, C, D, E }, "nothing after: the end");
    }

    [Fact]
    public void An_anchor_not_in_the_list_appends()
    {
        ItemOrder.Arrange(All, [A], new Note { Id = 9 }, after: false).Should().Equal(B, C, D, E, A);
    }

    [Fact]
    public void Texts_name_and_count_items()
    {
        ItemTexts.Describe([A]).Should().Be("'A'");
        ItemTexts.Describe([new Issue { Id = 7 }]).Should().Be("#7");
        ItemTexts.Describe([new Issue { Id = 1 }, new Issue { Id = 2 }]).Should().Be("2 issues");
        ItemTexts.Describe([new TaskItem { IsMilestone = true }, new TaskItem()]).Should().Be("2 milestones");
        ItemTexts.Name(new TaskItem { Id = 4 }).Should().Be("#4");
        ItemTexts.NounOf(ListType.Tasks).Should().Be("task");
        ItemTexts.Plural(1, "note").Should().Be("1 note");
    }
}
