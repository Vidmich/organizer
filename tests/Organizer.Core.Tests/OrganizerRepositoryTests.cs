using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public sealed class OrganizerRepositoryTests : IDisposable
{
    private readonly TempDataFolder _tmp = new();
    private readonly OrganizerRepository _repo;
    private readonly List<RepositoryChangedEventArgs> _events = [];

    public OrganizerRepositoryTests()
    {
        _repo = new OrganizerRepository(_tmp.NewStore());
        _repo.Changed += (_, e) => _events.Add(e);
    }

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public async Task Load_populates_projects_and_raises_reset()
    {
        _tmp.WriteProject("Zed");
        _tmp.WriteFile("Zed/Notes/0001-n.md", "---\nid: 1\ntitle: n\n---\n");
        _repo.IsLoaded.Should().BeFalse();
        _repo.Projects.Should().BeEmpty();
        _repo.DefaultProject.Should().BeNull();

        await _repo.LoadAsync();

        _repo.IsLoaded.Should().BeTrue();
        _repo.Projects.Select(p => p.Name).Should().Equal(Project.DefaultName, "Zed");
        _repo.DefaultProject!.IsDefault.Should().BeTrue();
        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.Reset);
    }

    [Fact]
    public async Task Find_helpers_are_case_insensitive()
    {
        await _repo.LoadAsync();
        var p = await _repo.CreateProjectAsync("Work");
        var l = await _repo.CreateListAsync(p, "Issues", ListType.Issues);
        var i = await _repo.CreateItemAsync(l, new Issue { Title = "x" });

        _repo.FindProject("work").Should().BeSameAs(p);
        _repo.FindProject(" WORK ").Should().BeSameAs(p);
        _repo.FindProject("nope").Should().BeNull();
        _repo.FindList(p, "issues").Should().BeSameAs(l);
        _repo.FindList(p, "tasks").Should().BeNull();
        _repo.FindItem(l, i.Id).Should().BeSameAs(i);
        _repo.FindItem(l, 99).Should().BeNull();
    }

    [Fact]
    public async Task Project_operations_update_snapshot_and_raise_events()
    {
        await _repo.LoadAsync();
        var before = _repo.Projects;

        var p = await _repo.CreateProjectAsync("Beta");
        var a = await _repo.CreateProjectAsync("Alpha");
        _repo.Projects.Should().Equal(_repo.DefaultProject!, a, p);
        before.Should().HaveCount(1, "snapshots are immutable");

        await _repo.RenameProjectAsync(p, "Zeta");
        await _repo.RenameProjectAsync(p, "Zeta");
        await _repo.DeleteProjectAsync(a);

        _repo.Projects.Select(x => x.Name).Should().Equal(Project.DefaultName, "Zeta");
        _events.Skip(1).Select(e => (e.Kind, e.Project, e.PreviousName)).Should().Equal(
            (ChangeKind.ProjectAdded, p, null),
            (ChangeKind.ProjectAdded, a, null),
            (ChangeKind.ProjectRenamed, p, "Beta"),
            (ChangeKind.ProjectRemoved, a, null));
    }

    [Fact]
    public async Task A_new_project_can_start_with_an_issue_a_task_and_a_note_list()
    {
        await _repo.LoadAsync();
        _events.Clear();

        var p = await _repo.CreateProjectAsync("Work", standardLists: true);

        p.Lists.Select(l => (l.Name, l.Type)).Should().BeEquivalentTo(
            [("Issues", ListType.Issues), ("Tasks", ListType.Tasks), ("Notes", ListType.Notes)]);
        _events.Should().ContainSingle("the project is announced once, with its lists in place")
            .Which.Kind.Should().Be(ChangeKind.ProjectAdded);
        File.Exists(_tmp.Sub("Work", "Tasks", "_list.md")).Should().BeTrue();

        var reloaded = new OrganizerRepository(_tmp.NewStore());
        await reloaded.LoadAsync();
        reloaded.FindProject("Work")!.Lists.Should().HaveCount(3);

        (await _repo.CreateProjectAsync("Bare")).Lists.Should().BeEmpty("lists are only added when asked for");
    }

    [Fact]
    public async Task A_taken_over_folder_only_gets_the_kinds_of_list_it_lacks()
    {
        _tmp.WriteFile("Work/Bugs/_list.md", "---\ntype: issues\nnextId: 1\n---\n");
        _tmp.WriteFile("Work/Tasks", "a file where the list folder would go");
        await _repo.LoadAsync();

        var p = await _repo.CreateProjectAsync("Work", standardLists: true);

        p.Lists.Select(l => (l.Name, l.Type)).Should().BeEquivalentTo(
            [("Bugs", ListType.Issues), ("Tasks 2", ListType.Tasks), ("Notes", ListType.Notes)],
            "it has an issue list already, and 'Tasks' is taken by a file");
    }

    [Fact]
    public async Task List_and_item_operations_raise_events_with_context()
    {
        await _repo.LoadAsync();
        var p = _repo.DefaultProject!;
        var issues = await _repo.CreateListAsync(p, "Issues", ListType.Issues);
        var tasks = await _repo.CreateListAsync(p, "Tasks", ListType.Tasks);
        var item = await _repo.CreateItemAsync(issues, new Issue { Title = "x" });
        item.Body = "edited\n";
        await _repo.SaveItemAsync(item);
        var second = await _repo.CreateItemAsync(issues, new Issue { Title = "y" });
        await _repo.ReorderAsync(issues, [second, item]);
        var moved = await _repo.MoveItemAsync(item, tasks);
        await _repo.MoveItemAsync(moved, tasks);
        await _repo.DeleteItemAsync(second);
        await _repo.RenameListAsync(issues, "Bugs");
        await _repo.DeleteListAsync(issues);

        _events.Select(e => e.Kind).Should().Equal(
            ChangeKind.Reset,
            ChangeKind.ListAdded,
            ChangeKind.ListAdded,
            ChangeKind.ItemAdded,
            ChangeKind.ItemChanged,
            ChangeKind.ItemAdded,
            ChangeKind.ItemsReordered,
            ChangeKind.ItemMoved,
            ChangeKind.ItemRemoved,
            ChangeKind.ListRenamed,
            ChangeKind.ListRemoved);

        var move = _events.Single(e => e.Kind == ChangeKind.ItemMoved);
        move.Item.Should().BeSameAs(moved);
        move.List.Should().BeSameAs(tasks);
        move.Project.Should().BeSameAs(p);
        move.PreviousItem.Should().BeSameAs(item);
        move.PreviousList.Should().BeSameAs(issues);

        var removed = _events.Single(e => e.Kind == ChangeKind.ItemRemoved);
        removed.Item.Should().BeSameAs(second);
        removed.List.Should().BeSameAs(issues);

        var renamed = _events.Single(e => e.Kind == ChangeKind.ListRenamed);
        renamed.PreviousName.Should().Be("Issues");
        renamed.List!.Name.Should().Be("Bugs");

        p.Lists.Should().Equal(_repo.FindList(p, "Notes")!, tasks);
    }

    [Fact]
    public async Task List_move_and_reorder_raise_events_with_context()
    {
        await _repo.LoadAsync();
        var p = _repo.DefaultProject!;
        var q = await _repo.CreateProjectAsync("Q");
        var a = await _repo.CreateListAsync(p, "A", ListType.Notes);
        var b = await _repo.CreateListAsync(p, "B", ListType.Notes);
        var c = await _repo.CreateListAsync(q, "C", ListType.Notes);
        _events.Clear();

        await _repo.ReorderListsAsync(p, [b, a]);
        await _repo.MoveListAsync(b, q);
        await _repo.MoveListAsync(b, q);

        p.Lists.Should().Equal([a, _repo.FindList(p, "Notes")!], "lists left out of the reorder go last");
        q.Lists.Should().Equal(c, b);
        _repo.FindList(q, "B").Should().BeSameAs(b);
        _events.Select(e => e.Kind).Should().Equal(ChangeKind.ListsReordered, ChangeKind.ListMoved);
        _events[0].Project.Should().BeSameAs(p);
        var moved = _events[1];
        moved.List.Should().BeSameAs(b);
        moved.Project.Should().BeSameAs(q);
        moved.PreviousProject.Should().BeSameAs(p);
    }

    [Fact]
    public async Task Failed_store_operation_raises_no_event()
    {
        await _repo.LoadAsync();

        var act = () => _repo.DeleteProjectAsync(_repo.DefaultProject!);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _events.Should().ContainSingle(e => e.Kind == ChangeKind.Reset);
        _repo.Projects.Should().HaveCount(1);
    }

    [Fact]
    public async Task Throwing_subscriber_does_not_break_the_operation()
    {
        _repo.Changed += (_, _) => throw new InvalidOperationException("boom");
        await _repo.LoadAsync();

        var p = await _repo.CreateProjectAsync("P");

        _repo.Projects.Should().Contain(p);
        _events.Should().HaveCount(2, "the first subscriber still ran");
    }

    [Fact]
    public async Task Mutations_are_serialized()
    {
        await _repo.LoadAsync();
        var list = _repo.FindList(_repo.DefaultProject!, "Notes")!;

        var items = await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(i => Task.Run(() => _repo.CreateItemAsync(list, new Note { Title = $"n{i}" }))));

        items.Select(i => i.Id).OrderBy(i => i).Should().Equal(Enumerable.Range(1, 50));
        _events.Count(e => e.Kind == ChangeKind.ItemAdded).Should().Be(50);
    }
}
