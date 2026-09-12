using Organizer.Core.Model;

namespace Organizer.Core.Tests;

public class ItemTreeTests
{
    private static ItemList Tasks(params TaskItem[] tasks)
    {
        var project = new Project("P", @"C:\data\P");
        var list = new ItemList(project, "Tasks", ListType.Tasks, @"C:\data\P\Tasks");
        foreach (TaskItem task in tasks)
        {
            task.List = list;
            list.Items.Add(task);
        }

        return list;
    }

    [Fact]
    public void Tasks_sit_one_level_under_their_milestone()
    {
        var list = Tasks(
            new TaskItem { Id = 1, Title = "Release", IsMilestone = true },
            new TaskItem { Id = 2, Title = "Docs", ParentId = 1 },
            new TaskItem { Id = 3, Title = "Loose" });

        ItemTree.ParentOf(list, list.Items[1])!.Id.Should().Be(1);
        ItemTree.AncestorsOf(list, list.Items[1]).Select(a => a.Id).Should().Equal(1);
        ItemTree.DepthOf(list, list.Items[1]).Should().Be(1);
        ItemTree.DepthOf(list, list.Items[2]).Should().Be(0);
        ItemTree.ChildrenOf(list, list.Items[0]).Select(c => c.Id).Should().Equal(2);
        ItemTree.IsOrIsUnder(list, list.Items[1], list.Items[0]).Should().BeTrue();
        ItemTree.IsOrIsUnder(list, list.Items[0], list.Items[1]).Should().BeFalse();
        ItemTree.IsOrIsUnder(list, list.Items[0], list.Items[0]).Should().BeTrue();
    }

    [Fact]
    public void Broken_links_count_as_top_level()
    {
        var list = Tasks(
            new TaskItem { Id = 1, Title = "Missing parent", ParentId = 99 },
            new TaskItem { Id = 2, Title = "Self", IsMilestone = true, ParentId = 2 },
            new TaskItem { Id = 3, Title = "A", IsMilestone = true, ParentId = 4 },
            new TaskItem { Id = 4, Title = "B", IsMilestone = true, ParentId = 3 });

        foreach (Item item in list.Items)
        {
            ItemTree.ParentOf(list, item).Should().BeNull(item.Title);
            ItemTree.DepthOf(list, item).Should().Be(0);
        }
    }

    [Fact]
    public void Notes_do_not_nest_under_notes_they_sit_in_folders()
    {
        var project = new Project("P", @"C:\data\P");
        var list = new ItemList(project, "Notes", ListType.Notes, @"C:\data\P\Notes");
        var recipes = new NoteFolder(list, null, "Recipes", @"C:\data\P\Notes\Recipes");
        var sweet = new NoteFolder(list, recipes, "Sweet", @"C:\data\P\Notes\Recipes\Sweet");
        list.Folders.Add(recipes);
        recipes.Folders.Add(sweet);
        var pancakes = new Note { Id = 3, Title = "Pancakes", Folder = sweet, List = list };
        var loose = new Note { Id = 4, Title = "Loose", ParentId = 3, List = list };
        list.Items.Add(pancakes);
        list.Items.Add(loose);

        ItemTree.ParentOf(list, loose).Should().BeNull("a note cannot hold notes");
        new Note().CanHoldItems.Should().BeFalse();
        new Note().CanBeNested.Should().BeFalse();

        sweet.RelativePath.Should().Be("Recipes/Sweet");
        sweet.Depth.Should().Be(1);
        sweet.Ancestors().Should().Equal(recipes);
        recipes.Descendants().Should().Equal(sweet);
        sweet.IsOrIsUnder(recipes).Should().BeTrue();
        recipes.IsOrIsUnder(sweet).Should().BeFalse();
        sweet.Items.Should().Equal(pancakes);
        recipes.Items.Should().BeEmpty();
        recipes.AllItems().Should().Equal(pancakes);
        list.AllFolders().Should().Equal(recipes, sweet);
        list.FindFolder("recipes/SWEET").Should().BeSameAs(sweet);
        list.FindFolder("Recipes/Salty").Should().BeNull();
        list.FindFolder("").Should().BeNull();
        list.FolderAt(@"c:\data\p\notes\recipes\sweet").Should().BeSameAs(sweet);
        list.FolderAt(@"C:\data\P\Notes").Should().BeNull("the list folder itself is not a NoteFolder");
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
