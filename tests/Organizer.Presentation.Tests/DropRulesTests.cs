using Organizer.Core.Model;

namespace Organizer.Presentation.Tests;

public class DropRulesTests
{
    private readonly Project _project = new("P", @"C:\data\P");

    private ItemList NewList(string name, ListType type)
    {
        var list = new ItemList(_project, name, type, $@"C:\data\P\{name}");
        _project.Lists.Add(list);
        return list;
    }

    private static T Add<T>(ItemList list, T item)
        where T : Item
    {
        item.List = list;
        item.Order = item.Id * 10;
        list.Items.Add(item);
        return item;
    }

    private static NoteFolder Folder(ItemList list, string name, NoteFolder? parent = null)
    {
        var folder = new NoteFolder(list, parent, name, $@"{list.Path}\{name}");
        (parent?.Folders ?? list.Folders).Add(folder);
        return folder;
    }

    // ---------------------------------------------------------------- tasks list fixture

    private sealed class Tasks
    {
        public Tasks(DropRulesTests t)
        {
            List = t.NewList("Tasks", ListType.Tasks);
            Release = Add(List, new TaskItem { Id = 1, Title = "Release", IsMilestone = true });
            Docs = Add(List, new TaskItem { Id = 2, Title = "Docs", ParentId = 1 });
            Ship = Add(List, new TaskItem { Id = 3, Title = "Ship", ParentId = 1 });
            Loose = Add(List, new TaskItem { Id = 4, Title = "Loose" });
            Other = Add(List, new TaskItem { Id = 5, Title = "Other" });

            // Release, Docs (+2 sub-tasks), Ship, "Unscheduled", Loose, Other
            Rows = [new ItemDropRow(Release), new ItemDropRow(Docs), new SubTaskDropRow(Docs), new SubTaskDropRow(Docs),
                new ItemDropRow(Ship), new GroupHeaderDropRow(), new ItemDropRow(Loose), new ItemDropRow(Other)];
        }

        public ItemList List { get; }

        public TaskItem Release { get; }

        public TaskItem Docs { get; }

        public TaskItem Ship { get; }

        public TaskItem Loose { get; }

        public TaskItem Other { get; }

        public DropRow[] Rows { get; }

        public ListDropDecision Between(int index, bool manual = true, bool foreign = false, params Item[] items) =>
            ListDrop.Between(new ListDropPage(List, manual), items, foreign, i => Rows[i], Rows.Length, index);
    }

    [Fact]
    public void Between_takes_the_milestone_of_the_row_below()
    {
        var t = new Tasks(this);

        ListDropDecision d = t.Between(index: 4, items: t.Loose); // above Ship

        d.Kind.Should().Be(DropKind.Move);
        d.Caption.Should().Be("Move 'Loose' to milestone 'Release'");
        (d.Parent, d.ParentChange, d.Anchor, d.After, d.Reorder).Should().Be((1, true, t.Ship, false, true));
    }

    [Fact]
    public void Right_after_a_milestone_means_inside_it()
    {
        var t = new Tasks(this);
        var rows = new DropRow[] { new ItemDropRow(t.Release), new GroupHeaderDropRow(), new ItemDropRow(t.Loose) };

        ListDropDecision d = ListDrop.Between(new ListDropPage(t.List, true), [t.Other], false, i => rows[i], rows.Length, 1);

        (d.Parent, d.Anchor, d.After).Should().Be((1, t.Release, true));
    }

    [Fact]
    public void Among_a_tasks_sub_tasks_counts_as_right_after_the_task()
    {
        var t = new Tasks(this);

        ListDropDecision d = t.Between(index: 3, items: t.Loose); // between Docs' two sub-tasks

        (d.Parent, d.Anchor, d.After).Should().Be((1, t.Ship, false), "the next real row below is Ship");
        ListDropDecision lastSub = t.Between(index: 2, items: t.Loose); // between Docs and its first sub-task
        lastSub.Anchor.Should().BeSameAs(t.Ship);
    }

    [Fact]
    public void Below_the_header_is_unscheduled()
    {
        var t = new Tasks(this);

        ListDropDecision d = t.Between(index: 6, items: t.Docs); // between the header and Loose

        d.Caption.Should().Be("Move 'Docs' to Unscheduled");
        (d.Parent, d.ParentChange, d.Anchor).Should().Be((null, true, t.Loose));
    }

    [Fact]
    public void A_selection_dropped_on_its_own_edge_does_nothing()
    {
        var t = new Tasks(this);

        t.Between(index: 8, items: t.Other).Kind.Should().Be(DropKind.None, "after itself at the end");
        t.Between(index: 0, items: t.Release).Kind.Should().Be(DropKind.None, "before itself at the start");
        t.Between(index: 7, items: [t.Loose, t.Other]).Kind.Should().Be(DropKind.None, "between two dragged rows");
    }

    [Fact]
    public void A_milestone_cannot_be_dropped_inside_itself()
    {
        var t = new Tasks(this);

        t.Between(index: 4, items: t.Release).Should().Be(ListDropDecision.Refused("Cannot move 'Release' into itself"));
    }

    [Fact]
    public void Reordering_needs_the_manual_order_but_a_move_to_another_group_does_not()
    {
        var t = new Tasks(this);

        t.Between(index: 6, manual: false, items: t.Other).Should().Be(ListDropDecision.Refused("Sort by 'Manual order' to reorder"));
        ListDropDecision regroup = t.Between(index: 4, manual: false, items: t.Other);
        (regroup.Kind, regroup.Reorder, regroup.ParentChange).Should().Be((DropKind.Move, false, true));
    }

    [Fact]
    public void A_plain_reorder_names_its_neighbour()
    {
        var t = new Tasks(this);

        t.Between(index: 6, items: t.Other).Caption.Should().Be("Move 'Other' before 'Loose'");
        var flat = new DropRow[] { new ItemDropRow(t.Loose), new ItemDropRow(t.Other) };
        ListDrop.Between(new ListDropPage(t.List, true), [t.Loose], false, i => flat[i], 2, 2).Caption.Should().Be("Move 'Loose' after 'Other'");
        ListDrop.Between(new ListDropPage(t.List, true), [t.Loose], false, i => flat[i], 0, 0).Caption.Should().Be("Move 'Loose' to the end");
    }

    [Fact]
    public void Items_from_another_list_are_moved_here()
    {
        var t = new Tasks(this);
        ItemList issues = NewList("Issues", ListType.Issues);
        Issue bug = Add(issues, new Issue { Id = 7, Title = "Bug" });

        ListDropDecision d = t.Between(index: 4, foreign: true, items: bug);

        d.Caption.Should().Be("Move 'Bug' here");
        (d.Parent, d.ParentChange).Should().Be((1, true));
    }

    [Fact]
    public void Onto_a_milestone_nests_tasks_but_not_milestones()
    {
        var t = new Tasks(this);
        TaskItem other = Add(t.List, new TaskItem { Id = 9, Title = "Later", IsMilestone = true });
        var page = new ListDropPage(t.List, true);

        ListDropDecision d = ListDrop.Onto(page, [t.Loose], false, new ItemDropRow(t.Release));
        d.Caption.Should().Be("Move 'Loose' to milestone 'Release'");
        (d.Parent, d.ParentChange).Should().Be((1, true));

        ListDrop.Onto(page, [other], false, new ItemDropRow(t.Release)).Should().Be(ListDropDecision.Refused("Milestones cannot be nested"));
        ListDrop.Onto(page, [t.Docs, t.Ship], false, new ItemDropRow(t.Release)).Kind.Should().Be(DropKind.None, "already there");
        ListDrop.Onto(page, [t.Release], false, new ItemDropRow(t.Release)).Kind.Should().Be(DropKind.None, "onto itself");
        ListDrop.Onto(page, [t.Loose], false, new ItemDropRow(t.Other)).Kind.Should().Be(DropKind.None, "a task holds nothing");
    }

    [Fact]
    public void Onto_the_header_unschedules()
    {
        var t = new Tasks(this);
        var page = new ListDropPage(t.List, true);

        ListDrop.Onto(page, [t.Docs], false, new GroupHeaderDropRow()).Caption.Should().Be("Move 'Docs' to Unscheduled");
        ListDrop.Onto(page, [t.Loose], false, new GroupHeaderDropRow()).Kind.Should().Be(DropKind.None, "already unscheduled");
        ListDrop.Onto(page, [t.Release], false, new GroupHeaderDropRow()).Kind.Should().Be(DropKind.None, "a milestone is never scheduled");
    }

    // ---------------------------------------------------------------- notes and issues

    [Fact]
    public void Notes_go_into_folders_and_into_the_shown_folder_between_rows()
    {
        ItemList notes = NewList("Notes", ListType.Notes);
        NoteFolder ideas = Folder(notes, "Ideas");
        Note top = Add(notes, new Note { Id = 1, Title = "Top" });
        Note inIdeas = Add(notes, new Note { Id = 2, Title = "Idea", Folder = ideas });

        ListDropDecision onto = ListDrop.Onto(new ListDropPage(notes, true), [top], false, new FolderDropRow(ideas));
        onto.Caption.Should().Be("Move 'Top' into 'Ideas'");
        (onto.Folder, onto.FolderChange).Should().Be((ideas, true));
        ListDrop.Onto(new ListDropPage(notes, true), [inIdeas], false, new FolderDropRow(ideas)).Kind.Should().Be(DropKind.None);

        var rows = new DropRow[] { new FolderDropRow(ideas), new ItemDropRow(top) };
        ListDropDecision between = ListDrop.Between(new ListDropPage(notes, false), [inIdeas], false, i => rows[i], 2, 2);
        between.Caption.Should().Be("Move 'Idea' to the top level");
        (between.Folder, between.FolderChange, between.Reorder).Should().Be((null, true, false));

        var inside = new DropRow[] { new ItemDropRow(inIdeas) };
        ListDrop.Between(new ListDropPage(notes, true, ideas), [top], false, i => inside[i], 1, 1).Caption.Should().Be("Move 'Top' into 'Ideas'");
    }

    [Fact]
    public void Nothing_is_dropped_onto_rows_of_an_issues_list()
    {
        ItemList issues = NewList("Issues", ListType.Issues);
        Issue a = Add(issues, new Issue { Id = 1, Title = "A" });

        ListDrop.Onto(new ListDropPage(issues, true), [a], false, new ItemDropRow(a)).Kind.Should().Be(DropKind.None);
    }

    // ---------------------------------------------------------------- the tree

    [Fact]
    public void Tree_items_move_to_other_lists_and_reorder_before_an_item()
    {
        var t = new Tasks(this);
        ItemList issues = NewList("Issues", ListType.Issues);

        TreeDropDecision toList = TreeDrop.Items([t.Loose], t.List, new ListDropNode(issues));
        (toList.Kind, toList.Action, toList.List, toList.Caption).Should().Be((DropKind.Move, TreeDropAction.MoveToList, issues, "Move 'Loose' to P/Issues"));

        TreeDropDecision before = TreeDrop.Items([t.Loose], t.List, new ItemDropNode(t.Other));
        (before.List, before.Before, before.Caption).Should().Be((t.List, t.Other, "Move 'Loose' before 'Other'"));

        Issue bug = Add(issues, new Issue { Id = 7, Title = "Bug" });
        TreeDrop.Items([t.Loose], t.List, new ItemDropNode(bug)).Caption.Should().Be("Move 'Loose' to P/Issues, before 'Bug'");
        TreeDrop.Items([t.Loose], t.List, new NewItemDropNode(issues)).List.Should().BeSameAs(issues);
    }

    [Fact]
    public void Tree_drops_on_the_own_list_unnest_or_unfolder()
    {
        var t = new Tasks(this);
        TreeDropDecision d = TreeDrop.Items([t.Docs], t.List, new ListDropNode(t.List));
        (d.Action, d.Parent, d.Caption).Should().Be((TreeDropAction.AssignParent, (Item?)null, "Move 'Docs' to Unscheduled"));
        TreeDrop.Items([t.Loose], t.List, new ListDropNode(t.List)).Kind.Should().Be(DropKind.None, "already at the top");

        ItemList notes = NewList("Notes", ListType.Notes);
        NoteFolder ideas = Folder(notes, "Ideas");
        Note idea = Add(notes, new Note { Id = 1, Title = "Idea", Folder = ideas });
        TreeDropDecision top = TreeDrop.Items([idea], notes, new ListDropNode(notes));
        (top.Action, top.Folder, top.Caption).Should().Be((TreeDropAction.AssignFolder, (NoteFolder?)null, "Move 'Idea' to the top level"));
    }

    [Fact]
    public void Tree_milestones_take_tasks_of_their_own_list()
    {
        var t = new Tasks(this);

        TreeDropDecision d = TreeDrop.Items([t.Loose], t.List, new ItemDropNode(t.Release));
        (d.Action, d.Parent, d.Caption).Should().Be((TreeDropAction.AssignParent, (Item?)t.Release, "Move 'Loose' to milestone 'Release'"));
        TreeDrop.Items([t.Docs], t.List, new ItemDropNode(t.Release)).Should().Be(TreeDropDecision.Refused("Already in 'Release'"));
        TreeDrop.Items([t.Release], t.List, new ItemDropNode(t.Release)).Kind.Should().Be(DropKind.None, "a milestone is not nestable, and not a position for itself");
    }

    [Fact]
    public void Tree_folders_take_notes()
    {
        ItemList notes = NewList("Notes", ListType.Notes);
        NoteFolder ideas = Folder(notes, "Ideas");
        Note top = Add(notes, new Note { Id = 1, Title = "Top" });
        Note idea = Add(notes, new Note { Id = 2, Title = "Idea", Folder = ideas });

        TreeDrop.Items([top], notes, new FolderDropNode(ideas)).Should().Match<TreeDropDecision>(d => d.Action == TreeDropAction.AssignFolder && d.Folder == ideas);
        TreeDrop.Items([idea], notes, new FolderDropNode(ideas)).Should().Be(TreeDropDecision.Refused("Already in 'Ideas'"));

        ItemList other = NewList("Other", ListType.Notes);
        TreeDropDecision across = TreeDrop.Items([Add(other, new Note { Id = 5, Title = "X" })], other, new FolderDropNode(ideas));
        (across.Action, across.List, across.Folder, across.Caption).Should().Be((TreeDropAction.MoveToList, notes, ideas, "Move 'X' to P/Notes, into 'Ideas'"));
    }

    [Fact]
    public void Projects_take_no_items()
    {
        var t = new Tasks(this);

        TreeDrop.Items([t.Loose], t.List, new ProjectDropNode(_project)).Should().Be(TreeDropDecision.Refused("Drop on a list"));
    }

    [Fact]
    public void Tree_folders_move_within_their_list_only()
    {
        ItemList notes = NewList("Notes", ListType.Notes);
        NoteFolder ideas = Folder(notes, "Ideas");
        NoteFolder sweet = Folder(notes, "Sweet", ideas);
        NoteFolder recipes = Folder(notes, "Recipes");
        ItemList other = NewList("Other", ListType.Notes);

        TreeDrop.Folder(sweet, new ListDropNode(notes)).Should().Match<TreeDropDecision>(d => d.Action == TreeDropAction.MoveFolder && d.Folder == null && d.Caption == "Move folder 'Sweet' to the top level");
        TreeDrop.Folder(ideas, new ListDropNode(notes)).Should().Be(TreeDropDecision.Refused("Already at the top level"));
        TreeDrop.Folder(ideas, new FolderDropNode(sweet)).Should().Be(TreeDropDecision.Refused("Cannot move folder 'Ideas' into itself"));
        TreeDrop.Folder(sweet, new FolderDropNode(ideas)).Should().Be(TreeDropDecision.Refused("Already in 'Ideas'"));
        TreeDrop.Folder(sweet, new FolderDropNode(recipes)).Should().Match<TreeDropDecision>(d => d.Folder == recipes && d.Caption == "Move folder 'Sweet' into 'Recipes'");
        TreeDrop.Folder(sweet, new ListDropNode(other)).Should().Be(TreeDropDecision.Refused("Folders stay in their list; drop on a folder or on the list"));
        TreeDrop.Folder(sweet, new ProjectDropNode(_project)).Kind.Should().Be(DropKind.None);
    }
}
