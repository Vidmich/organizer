using Organizer.Core.History;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

/// <summary>The history of issues and tasks: <c>.history/NNNN.jsonl</c> next to the item files.</summary>
public sealed class ItemHistoryTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 4, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDataFolder _tmp = new();
    private readonly TestTimeProvider _time = new(T0);
    private OrganizerRepository _repo = null!;
    private Project _work = null!;
    private ItemList _bugs = null!;
    private ItemList _tasks = null!;

    public async Task InitializeAsync()
    {
        _repo = new OrganizerRepository(_tmp.NewStore(_time));
        await _repo.LoadAsync();
        _work = await _repo.CreateProjectAsync("Work");
        _bugs = await _repo.CreateListAsync(_work, "Bugs", ListType.Issues);
        _tasks = await _repo.CreateListAsync(_work, "Todo", ListType.Tasks);
    }

    public Task DisposeAsync()
    {
        _tmp.Dispose();
        return Task.CompletedTask;
    }

    private string HistoryPath(ItemList list, int id) => ItemHistoryFile.PathFor(list.Path, id);

    private async Task<IReadOnlyList<HistoryEntry>> Recorded(ItemList list, int id) =>
        await ItemHistoryFile.ReadAllAsync(HistoryPath(list, id));

    private void Later(double minutes) => _time.Advance(TimeSpan.FromMinutes(minutes));

    private async Task<Issue> NewIssue(string title = "Crash", string body = "first\n") =>
        (Issue)await _repo.CreateItemAsync(_bugs, new Issue { Title = title, Body = body });

    // ---------------------------------------------------------------- recording

    [Fact]
    public async Task Creating_an_issue_records_its_first_version()
    {
        Issue issue = await NewIssue();

        HistoryEntry created = (await Recorded(_bugs, issue.Id)).Should().ContainSingle().Subject;
        created.Kind.Should().Be(HistoryKind.Created);
        created.Source.Should().Be(HistorySource.App);
        created.At.Should().Be(T0);
        created.ToItem().Should().BeOfType<Issue>().Which.Body.Should().Be("first\n");
        File.Exists(_tmp.Sub("Work", "Bugs", ".history", "0001.jsonl")).Should().BeTrue();
    }

    [Fact]
    public async Task Notes_keep_no_history()
    {
        ItemList notes = await _repo.CreateListAsync(_work, "Notes", ListType.Notes);
        Item note = await _repo.CreateItemAsync(notes, new Note { Title = "n" });
        note.Body = "changed\n";
        await _repo.SaveItemAsync(note);

        Directory.Exists(Path.Combine(notes.Path, ItemHistoryFile.FolderName)).Should().BeFalse();
        (await _repo.ReadHistoryAsync(note)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_edit_records_what_changed_and_the_new_version()
    {
        Issue issue = await NewIssue();
        Later(5);

        issue.Status = IssueStatus.Resolved;
        issue.Labels = ["bug", "ui"];
        issue.Body = "second\n";
        await _repo.SaveItemAsync(issue);

        HistoryEntry edit = (await Recorded(_bugs, issue.Id))[^1];
        edit.Kind.Should().Be(HistoryKind.Edited);
        edit.At.Should().Be(T0.AddMinutes(5));
        edit.Changes.Should().Equal(
            new FieldChange(HistoryDiff.Status, "planned", "resolved"),
            new FieldChange(HistoryDiff.Labels, null, "bug, ui"));
        edit.BodyChanged.Should().BeTrue();
        edit.ToItem().Body.Should().Be("second\n");
    }

    [Fact]
    public async Task Saves_in_quick_succession_are_one_entry()
    {
        Issue issue = await NewIssue();
        Later(5);
        issue.Title = "Crash on start";
        await _repo.SaveItemAsync(issue);
        Later(1);
        issue.Title = "Crash at start";
        issue.Priority = Priority.High;
        await _repo.SaveItemAsync(issue);
        Later(1.5);
        issue.Priority = Priority.Medium;
        await _repo.SaveItemAsync(issue);

        var entries = await Recorded(_bugs, issue.Id);
        entries.Should().HaveCount(2, "the three saves came within two minutes of each other");
        entries[1].Changes.Should().Equal([new FieldChange(HistoryDiff.Title, "Crash", "Crash at start")], "the priority went back");
        entries[1].At.Should().Be(T0.AddMinutes(7.5));

        Later(3);
        issue.Body = "later\n";
        await _repo.SaveItemAsync(issue);
        (await Recorded(_bugs, issue.Id)).Should().HaveCount(3);
    }

    [Fact]
    public async Task Quick_edits_right_after_creating_stay_part_of_the_creation()
    {
        Issue issue = await NewIssue();
        Later(0.5);
        issue.Body = "typed on\n";
        await _repo.SaveItemAsync(issue);

        HistoryEntry created = (await Recorded(_bugs, issue.Id)).Should().ContainSingle().Subject;
        created.Kind.Should().Be(HistoryKind.Created);
        created.ToItem().Body.Should().Be("typed on\n");
    }

    [Fact]
    public async Task Changes_through_the_MCP_server_are_told_apart_and_not_merged_with_the_app()
    {
        Issue issue = await NewIssue();
        Later(0.5);
        using (HistoryContext.Use(HistorySource.Mcp))
        {
            issue.Status = IssueStatus.InProgress;
            await _repo.SaveItemAsync(issue);
        }

        Later(0.5);
        issue.Status = IssueStatus.Resolved;
        await _repo.SaveItemAsync(issue);

        (await Recorded(_bugs, issue.Id)).Select(e => (e.Kind, e.Source)).Should().Equal(
            (HistoryKind.Created, HistorySource.App),
            (HistoryKind.Edited, HistorySource.Mcp),
            (HistoryKind.Edited, HistorySource.App));
    }

    [Fact]
    public async Task A_save_or_reorder_that_changes_nothing_is_not_recorded()
    {
        Issue a = await NewIssue("A");
        Issue b = await NewIssue("B");
        Later(10);

        await _repo.SaveItemAsync(a);
        await _repo.ReorderAsync(_bugs, [b, a]);

        (await Recorded(_bugs, a.Id)).Should().ContainSingle();
        (await Recorded(_bugs, b.Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task Task_fields_and_milestones_are_named_in_the_changes()
    {
        var release = (TaskItem)await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "Release", IsMilestone = true });
        var task = (TaskItem)await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "Docs" });
        Later(5);

        task.ParentId = release.Id;
        task.Due = new DateOnly(2026, 12, 1);
        task.Done = true;
        await _repo.SaveItemAsync(task);

        (await Recorded(_tasks, task.Id))[^1].Changes.Should().Equal(
            new FieldChange(HistoryDiff.Milestone, null, "#1 Release"),
            new FieldChange(HistoryDiff.Done, "no", "yes"),
            new FieldChange(HistoryDiff.Due, null, "2026-12-01"));
    }

    // ---------------------------------------------------------------- changes made outside

    [Fact]
    public async Task An_edit_of_the_file_outside_is_recorded_as_such()
    {
        Issue issue = await NewIssue();
        Later(5);
        File.WriteAllText(issue.FilePath, File.ReadAllText(issue.FilePath).Replace("status: planned", "status: closed"));

        await _repo.SyncAsync([issue.FilePath]);

        HistoryEntry outside = (await Recorded(_bugs, issue.Id))[^1];
        outside.Source.Should().Be(HistorySource.Outside);
        outside.Changes.Should().Equal(new FieldChange(HistoryDiff.Status, "planned", "closed"));
    }

    [Fact]
    public async Task A_file_added_outside_starts_its_history()
    {
        _tmp.WriteFile("Work/Bugs/0007-copied.md", "---\nid: 7\ntitle: Copied\n---\nbody\n");

        await _repo.SyncAsync([_tmp.Sub("Work", "Bugs", "0007-copied.md")]);

        HistoryEntry created = (await Recorded(_bugs, 7)).Should().ContainSingle().Subject;
        (created.Kind, created.Source).Should().Be((HistoryKind.Created, HistorySource.Outside));
    }

    [Fact]
    public async Task An_unseen_outside_edit_is_recorded_before_the_next_save()
    {
        Issue issue = await NewIssue();
        Later(5);
        File.WriteAllText(issue.FilePath, File.ReadAllText(issue.FilePath).Replace("first", "edited elsewhere"));
        Later(5);

        issue.Title = "Renamed"; // the page still holds the old body: the save brings it back
        await _repo.SaveItemAsync(issue);

        var entries = await Recorded(_bugs, issue.Id);
        entries.Select(e => (e.Kind, e.Source)).Should().Equal(
            (HistoryKind.Created, HistorySource.App),
            (HistoryKind.Edited, HistorySource.Outside),
            (HistoryKind.Edited, HistorySource.App));
        entries[1].ToItem().Body.Should().Be("edited elsewhere\n", "the outside version is kept");
        entries[2].BodyChanged.Should().BeTrue();
    }

    [Fact]
    public async Task An_item_from_before_history_keeps_its_old_version_on_the_first_edit()
    {
        _tmp.WriteFile("Work/Bugs/0009-old.md", "---\nid: 9\ntitle: Old\nupdated: 2026-01-02T03:04:05+00:00\n---\nold body\n");
        var repo = new OrganizerRepository(_tmp.NewStore(_time));
        await repo.LoadAsync();
        Item old = repo.FindItem(repo.FindList(repo.FindProject("Work")!, "Bugs")!, 9)!;

        IReadOnlyList<HistoryEntry> shown = await repo.ReadHistoryAsync(old);
        shown.Should().ContainSingle().Which.IsUnrecorded.Should().BeTrue();
        shown[0].Kind.Should().Be(HistoryKind.Recorded);

        old.Body = "new body\n";
        await repo.SaveItemAsync(old);

        var entries = await Recorded(_bugs, 9);
        entries.Select(e => (e.Kind, e.Source)).Should().Equal((HistoryKind.Recorded, HistorySource.Unknown), (HistoryKind.Edited, HistorySource.App));
        entries[0].At.Should().Be(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        entries[0].ToItem().Body.Should().Be("old body\n");
    }

    // ---------------------------------------------------------------- reading

    [Fact]
    public async Task The_history_reads_newest_first_and_shows_an_unrecorded_current_state()
    {
        Issue issue = await NewIssue();
        Later(5);
        issue.Priority = Priority.Low;
        await _repo.SaveItemAsync(issue);

        (await _repo.ReadHistoryAsync(issue)).Select(e => e.Kind).Should().Equal(HistoryKind.Edited, HistoryKind.Created);

        issue.Priority = Priority.Critical; // in memory, as after a reload the history did not see
        IReadOnlyList<HistoryEntry> shown = await _repo.ReadHistoryAsync(issue);
        shown.Should().HaveCount(3);
        shown[0].IsUnrecorded.Should().BeTrue();
        shown[0].Changes.Should().Equal(new FieldChange(HistoryDiff.Priority, "low", "critical"));
    }

    [Fact]
    public async Task The_history_folder_is_not_loaded_as_a_list_or_items()
    {
        Issue issue = await NewIssue();
        File.AppendAllText(HistoryPath(_bugs, issue.Id), "{ broken\n");

        var repo = new OrganizerRepository(_tmp.NewStore(_time));
        await repo.LoadAsync();

        repo.FindProject("Work")!.Lists.Select(l => l.Name).Should().BeEquivalentTo(["Bugs", "Todo"]);
        repo.Store.UnreadableFiles.Should().BeEmpty();
        (await repo.ReadHistoryAsync(repo.FindItem(repo.FindList(repo.FindProject("Work")!, "Bugs")!, issue.Id)!))
            .Should().ContainSingle("the broken line is skipped");
    }

    [Fact]
    public async Task A_line_cut_off_by_a_crash_is_skipped_and_the_next_entry_starts_a_new_line()
    {
        Issue issue = await NewIssue();
        File.AppendAllText(HistoryPath(_bugs, issue.Id), "{\"at\":\"2026-");
        Later(5);

        issue.Title = "After the crash";
        await _repo.SaveItemAsync(issue);

        var entries = await Recorded(_bugs, issue.Id);
        entries.Select(e => e.Kind).Should().Equal(HistoryKind.Created, HistoryKind.Edited);
        File.ReadAllLines(HistoryPath(_bugs, issue.Id)).Should().HaveCount(3);
    }

    // ---------------------------------------------------------------- moving, deleting, restoring

    [Fact]
    public async Task A_moved_item_takes_its_history_along()
    {
        ItemList other = await _repo.CreateListAsync(_work, "Other", ListType.Issues);
        await _repo.CreateItemAsync(other, new Issue { Title = "Taken" });
        Issue issue = await NewIssue();
        Later(5);

        Item moved = await _repo.MoveItemAsync(issue, other);

        File.Exists(HistoryPath(_bugs, issue.Id)).Should().BeFalse();
        var entries = await Recorded(other, moved.Id);
        entries.Select(e => e.Kind).Should().Equal(HistoryKind.Created, HistoryKind.Moved);
        entries[1].Changes.Should().Equal(new FieldChange(HistoryDiff.List, "Work/Bugs #1", "Work/Other #2"));
    }

    [Fact]
    public async Task A_deleted_item_takes_its_history_along()
    {
        Issue issue = await NewIssue();
        string path = HistoryPath(_bugs, issue.Id);

        await _repo.DeleteItemAsync(issue);

        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public async Task Restoring_brings_an_earlier_version_back_as_a_new_one()
    {
        Issue issue = await NewIssue();
        Later(5);
        issue.Title = "Changed";
        issue.Status = IssueStatus.Closed;
        issue.Body = "second\n";
        issue.Tags = ["x"];
        await _repo.SaveItemAsync(issue);
        Later(5);

        HistoryEntry first = (await _repo.ReadHistoryAsync(issue))[^1];
        await _repo.RestoreVersionAsync(issue, first);

        issue.Title.Should().Be("Crash");
        issue.Status.Should().Be(IssueStatus.Planned);
        issue.Body.Should().Be("first\n");
        issue.Tags.Should().BeEmpty();
        HistoryEntry restored = (await Recorded(_bugs, issue.Id))[^1];
        restored.Kind.Should().Be(HistoryKind.Restored);
        restored.Changes.Select(c => c.Field).Should().Equal(HistoryDiff.Title, HistoryDiff.Status, HistoryDiff.Tags);
    }

    [Fact]
    public async Task Restoring_a_task_leaves_out_a_milestone_that_is_gone()
    {
        var release = (TaskItem)await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "Release", IsMilestone = true });
        var task = (TaskItem)await _repo.CreateItemAsync(_tasks, new TaskItem { Title = "Docs", ParentId = release.Id, Priority = Priority.High });
        Later(5);
        task.Priority = Priority.Low;
        await _repo.SaveItemAsync(task);
        await _repo.DeleteItemAsync(release);

        await _repo.RestoreVersionAsync(task, (await _repo.ReadHistoryAsync(task))[^1]);

        task.Priority.Should().Be(Priority.High);
        task.ParentId.Should().BeNull();
    }

    [Fact]
    public void Combined_changes_drop_a_field_that_went_back()
    {
        HistoryDiff.Combine(
                [new FieldChange("title", "A", "B"), new FieldChange("status", "open", "closed")],
                [new FieldChange("title", "B", "C"), new FieldChange("status", "closed", "open"), new FieldChange("tags", null, "x")])
            .Should().Equal(new FieldChange("title", "A", "C"), new FieldChange("tags", null, "x"));
    }
}
