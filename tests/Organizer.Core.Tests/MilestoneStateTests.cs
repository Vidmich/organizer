using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

/// <summary>A milestone's Done follows its tasks (<see cref="MilestoneState"/>), applied by the repository after every change.</summary>
public sealed class MilestoneStateTests : IAsyncLifetime
{
    private readonly TempDataFolder _tmp = new();
    private readonly OrganizerRepository _repo;
    private readonly List<RepositoryChangedEventArgs> _events = [];
    private ItemList _tasks = null!;
    private TaskItem _milestone = null!;
    private TaskItem _a = null!;
    private TaskItem _b = null!;

    public MilestoneStateTests()
    {
        _repo = new OrganizerRepository(_tmp.NewStore());
    }

    public async Task InitializeAsync()
    {
        await _repo.LoadAsync();
        var work = await _repo.CreateProjectAsync("Work");
        _tasks = await _repo.CreateListAsync(work, "Tasks", ListType.Tasks);
        _milestone = (TaskItem)await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "M", IsMilestone = true });
        _a = (TaskItem)await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "a", ParentId = _milestone.Id, Done = true });
        _b = (TaskItem)await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "b", ParentId = _milestone.Id });
        _repo.Changed += (_, e) => _events.Add(e);
    }

    public Task DisposeAsync()
    {
        _tmp.Dispose();
        return Task.CompletedTask;
    }

    private IEnumerable<RepositoryChangedEventArgs> Derived => _events.Where(e => e.IsDerived);

    private bool DoneOnDisk(Item item) => _tmp.ReadFile(Path.GetRelativePath(_tmp.Path, item.FilePath)).Contains("done: true");

    [Fact]
    public void Derived_state_is_null_without_tasks_and_all_done_otherwise()
    {
        var list = new ItemList(new Project("P", "p"), "T", ListType.Tasks, "t");
        var m = new TaskItem { Id = 1, IsMilestone = true, Done = true };
        list.Items.Add(m);
        MilestoneState.DerivedDone(list, m).Should().BeNull();
        MilestoneState.IsDerived(list, m).Should().BeFalse();
        MilestoneState.DerivedDone(list, new TaskItem { Id = 9 }).Should().BeNull("only milestones derive");

        list.Items.Add(new TaskItem { Id = 2, ParentId = 1, Done = true });
        MilestoneState.DerivedDone(list, m).Should().BeTrue();
        list.Items.Add(new TaskItem { Id = 3, ParentId = 1 });
        MilestoneState.DerivedDone(list, m).Should().BeFalse();

        MilestoneState.Reconcile(list).Should().Equal(m);
        m.Done.Should().BeFalse();
        MilestoneState.Reconcile(list).Should().BeEmpty("already in line");
    }

    [Fact]
    public async Task Marking_the_last_open_task_done_completes_the_milestone()
    {
        _b.Done = true;
        await _repo.SaveItemAsync(_b);

        _milestone.Done.Should().BeTrue();
        DoneOnDisk(_milestone).Should().BeTrue();
        _events.Select(e => (e.Kind, e.Item, e.IsDerived)).Should().Equal(
            (ChangeKind.ItemChanged, _b, false),
            (ChangeKind.ItemChanged, _milestone, true));

        _events.Clear();
        _a.Done = false;
        await _repo.SaveItemAsync(_a);

        _milestone.Done.Should().BeFalse();
        DoneOnDisk(_milestone).Should().BeFalse();
        Derived.Should().ContainSingle().Which.Item.Should().BeSameAs(_milestone);
    }

    [Fact]
    public async Task Adding_an_open_task_reopens_a_done_milestone()
    {
        _b.Done = true;
        await _repo.SaveItemAsync(_b);
        _milestone.Done.Should().BeTrue();
        _events.Clear();

        var c = await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "c", ParentId = _milestone.Id });

        _milestone.Done.Should().BeFalse();
        _events.Select(e => (e.Kind, e.Item)).Should().Equal((ChangeKind.ItemAdded, c), (ChangeKind.ItemChanged, _milestone));
        _events[1].IsDerived.Should().BeTrue();
    }

    [Fact]
    public async Task Assigning_and_unassigning_tasks_updates_both_milestones()
    {
        var other = (TaskItem)await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "N", IsMilestone = true, Done = true });
        _events.Clear();

        _b.ParentId = other.Id; // the open task leaves M (all done now) for N (open now)
        await _repo.SaveItemAsync(_b);

        _milestone.Done.Should().BeTrue();
        other.Done.Should().BeFalse();
        Derived.Select(e => e.Item).Should().BeEquivalentTo([_milestone, other]);

        _events.Clear();
        _b.ParentId = null;
        await _repo.SaveItemAsync(_b);

        other.Done.Should().BeFalse("without tasks it keeps its state");
        Derived.Should().BeEmpty();
    }

    [Fact]
    public async Task Deleting_or_moving_away_the_open_task_completes_the_milestone()
    {
        await _repo.DeleteItemAsync(_b);

        _milestone.Done.Should().BeTrue();
        Derived.Should().ContainSingle();

        _events.Clear();
        var c = await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "c", ParentId = _milestone.Id });
        _milestone.Done.Should().BeFalse();

        var elsewhere = await _repo.CreateListAsync(_tasks.Project, "Backlog", ListType.Tasks);
        _events.Clear();
        await _repo.MoveItemAsync(c, elsewhere);

        _milestone.Done.Should().BeTrue();
        _events.Select(e => e.Kind).Should().Equal(ChangeKind.ItemMoved, ChangeKind.ItemChanged);
        _events[1].IsDerived.Should().BeTrue();
    }

    [Fact]
    public async Task A_milestone_with_tasks_cannot_be_marked_by_hand()
    {
        _milestone.Done = true;
        _milestone.Body = "notes";
        await _repo.SaveItemAsync(_milestone);

        _milestone.Done.Should().BeFalse("task b is open");
        _milestone.Body.Should().Be("notes");
        DoneOnDisk(_milestone).Should().BeFalse();
        Derived.Should().BeEmpty();
    }

    [Fact]
    public async Task A_milestone_without_tasks_keeps_its_own_state()
    {
        var empty = (TaskItem)await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "E", IsMilestone = true });
        _events.Clear();

        empty.Done = true;
        await _repo.SaveItemAsync(empty);

        empty.Done.Should().BeTrue();
        DoneOnDisk(empty).Should().BeTrue();
        Derived.Should().BeEmpty();
    }

    [Fact]
    public async Task Load_brings_milestones_in_line_with_their_files()
    {
        _tmp.WriteFile("Work/Tasks/0001-m.md", "---\nid: 1\ntitle: M\ndone: false\nmilestone: true\n---\n");
        _tmp.WriteFile("Work/Tasks/0002-a.md", "---\nid: 2\ntitle: a\ndone: true\nparent: 1\n---\n");
        _tmp.WriteFile("Work/Tasks/0003-b.md", "---\nid: 3\ntitle: b\ndone: true\nparent: 1\n---\n");
        var fresh = new OrganizerRepository(_tmp.NewStore());
        var events = new List<RepositoryChangedEventArgs>();
        fresh.Changed += (_, e) => events.Add(e);

        await fresh.LoadAsync();

        var list = fresh.FindList(fresh.FindProject("Work")!, "Tasks")!;
        var m = (TaskItem)fresh.FindItem(list, 1)!;
        m.Done.Should().BeTrue();
        _tmp.ReadFile("Work/Tasks/0001-m.md").Should().Contain("done: true");
        events.Select(e => (e.Kind, e.IsDerived)).Should().Equal((ChangeKind.Reset, false), (ChangeKind.ItemChanged, true));
        events[1].Item.Should().BeSameAs(m);
    }

    [Fact]
    public async Task External_change_of_a_task_file_updates_the_milestone()
    {
        File.WriteAllText(_b.FilePath, File.ReadAllText(_b.FilePath).Replace("done: false", "done: true"));

        await _repo.SyncAsync([_b.FilePath]);

        _milestone.Done.Should().BeTrue();
        DoneOnDisk(_milestone).Should().BeTrue();
        _events.Select(e => (e.Kind, e.IsExternal, e.IsDerived)).Should().Equal(
            (ChangeKind.ItemChanged, true, false),
            (ChangeKind.ItemChanged, false, true));
        _events[1].Item.Should().BeSameAs(_milestone);
    }

    [Fact]
    public void A_task_is_overdue_when_not_done_and_due_before_today()
    {
        var today = new DateOnly(2026, 10, 1);

        new TaskItem { Due = today.AddDays(-1) }.IsOverdue(today).Should().BeTrue();
        new TaskItem { Due = today }.IsOverdue(today).Should().BeFalse("due today is not late yet");
        new TaskItem { Due = today.AddDays(3) }.IsOverdue(today).Should().BeFalse();
        new TaskItem { Due = today.AddDays(-1), Done = true }.IsOverdue(today).Should().BeFalse("done tasks are never late");
        new TaskItem().IsOverdue(today).Should().BeFalse("no due date");
    }
}
