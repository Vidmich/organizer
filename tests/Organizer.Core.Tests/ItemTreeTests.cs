using Organizer.Core.Model;

namespace Organizer.Core.Tests;

public class ItemTreeTests
{
    private static ItemList Notes(params Note[] notes)
    {
        var project = new Project("P", @"C:\data\P");
        var list = new ItemList(project, "Notes", ListType.Notes, @"C:\data\P\Notes");
        foreach (Note note in notes)
        {
            note.List = list;
            list.Items.Add(note);
        }

        return list;
    }

    [Fact]
    public void Notes_nest_to_any_depth()
    {
        var list = Notes(
            new Note { Id = 1, Title = "Recipes" },
            new Note { Id = 2, Title = "Sweet", ParentId = 1 },
            new Note { Id = 3, Title = "Pancakes", ParentId = 2 },
            new Note { Id = 4, Title = "Loose" });

        ItemTree.ParentOf(list, list.Items[2])!.Id.Should().Be(2);
        ItemTree.AncestorsOf(list, list.Items[2]).Select(a => a.Id).Should().Equal(2, 1);
        ItemTree.DepthOf(list, list.Items[2]).Should().Be(2);
        ItemTree.DepthOf(list, list.Items[3]).Should().Be(0);
        ItemTree.ChildrenOf(list, list.Items[0]).Select(c => c.Id).Should().Equal(2);
        ItemTree.IsOrIsUnder(list, list.Items[2], list.Items[0]).Should().BeTrue();
        ItemTree.IsOrIsUnder(list, list.Items[0], list.Items[2]).Should().BeFalse();
        ItemTree.IsOrIsUnder(list, list.Items[0], list.Items[0]).Should().BeTrue();
    }

    [Fact]
    public void Broken_links_count_as_top_level()
    {
        var list = Notes(
            new Note { Id = 1, Title = "Missing parent", ParentId = 99 },
            new Note { Id = 2, Title = "Self", ParentId = 2 },
            new Note { Id = 3, Title = "A", ParentId = 4 },
            new Note { Id = 4, Title = "B", ParentId = 3 });

        foreach (Item item in list.Items)
        {
            ItemTree.ParentOf(list, item).Should().BeNull(item.Title);
            ItemTree.DepthOf(list, item).Should().Be(0);
        }
    }

    [Fact]
    public void Tasks_only_nest_under_milestones_and_milestones_never_nest()
    {
        var project = new Project("P", @"C:\data\P");
        var list = new ItemList(project, "Tasks", ListType.Tasks, @"C:\data\P\Tasks");
        var milestone = new TaskItem { Id = 1, Title = "Release", IsMilestone = true, ParentId = 3 };
        var task = new TaskItem { Id = 2, Title = "Docs", ParentId = 1 };
        var plain = new TaskItem { Id = 3, Title = "Plain" };
        var under = new TaskItem { Id = 4, Title = "Under a plain task", ParentId = 3 };
        list.Items.Add(milestone);
        list.Items.Add(task);
        list.Items.Add(plain);
        list.Items.Add(under);

        ItemTree.ParentOf(list, task).Should().BeSameAs(milestone);
        ItemTree.ParentOf(list, milestone).Should().BeNull("a milestone cannot be nested");
        ItemTree.ParentOf(list, under).Should().BeNull("only milestones hold tasks");
        ItemTree.ChildrenOf(list, milestone).Should().Equal(task);
    }

    [Fact]
    public void Issues_do_not_nest()
    {
        var project = new Project("P", @"C:\data\P");
        var list = new ItemList(project, "Issues", ListType.Issues, @"C:\data\P\Issues");
        list.Items.Add(new Issue { Id = 1, Title = "a" });
        list.Items.Add(new Issue { Id = 2, Title = "b", ParentId = 1 });

        ItemTree.ParentOf(list, list.Items[1]).Should().BeNull();
    }
}
