using System.Text;
using Microsoft.Extensions.Logging;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public sealed class FileOrganizerStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 11, 10, 15, 0, TimeSpan.Zero);

    private readonly TempDataFolder _tmp = new();
    private readonly TestTimeProvider _time = new(T0);
    private readonly FileOrganizerStore _store;

    public FileOrganizerStoreTests()
    {
        _store = _tmp.NewStore(_time);
    }

    public void Dispose() => _tmp.Dispose();

    // ---------------------------------------------------------------- loading

    [Fact]
    public async Task LoadAll_creates_root_and_default_project()
    {
        Directory.Delete(_tmp.Path);

        var projects = await _store.LoadAllAsync();

        Directory.Exists(_tmp.Sub(Project.DefaultName)).Should().BeTrue();
        _tmp.ReadFile($"{Project.DefaultName}/_project.md").Should().Be("---\nisDefault: true\ncreated: 2026-09-11T10:15:00+00:00\n---\n");
        var def = projects.Should().ContainSingle().Subject;
        def.Name.Should().Be(Project.DefaultName);
        def.IsDefault.Should().BeTrue();
        def.Created.Should().Be(T0);
        var notes = def.Lists.Should().ContainSingle("a fresh data folder starts with one notes list").Subject;
        notes.Name.Should().Be(FileOrganizerStore.DefaultListName);
        notes.Type.Should().Be(ListType.Notes);
        notes.Items.Should().BeEmpty();
        _tmp.ReadFile($"{Project.DefaultName}/Notes/_list.md").Should().Be("---\ntype: notes\nnextId: 1\norder: 0\ncreated: 2026-09-11T10:15:00+00:00\n---\n");
    }

    [Fact]
    public async Task LoadAll_reads_existing_tree_and_infers_missing_metadata()
    {
        _tmp.WriteFile("Alpha/_project.md", "---\ncreated: 2026-01-01T00:00:00+00:00\n---\n\nAlpha project.\n");
        _tmp.WriteFile("Alpha/Issues/_list.md", "---\ntype: issues\nnextId: 5\norder: 1\ncreated: 2026-01-01T00:00:00+00:00\n---\n");
        _tmp.WriteFile("Alpha/Issues/0001-first.md", "---\nid: 1\ntitle: First\nstatus: open\norder: 1\n---\n");
        _tmp.WriteFile("Alpha/Issues/0002-second.md", "---\nid: 2\ntitle: Second\nstatus: closed\norder: 0\n---\n");
        _tmp.WriteFile("Alpha/Issues/0009-late.md", "---\nid: 9\ntitle: Late\n---\n");
        _tmp.WriteFile("Alpha/Issues/readme.md", "not an item\n");
        _tmp.WriteFile("Alpha/Bugs/0003-plain.md", "# Plain heading\n\nno front matter\n");
        _tmp.WriteFile("Alpha/Notes/0001-n.md", "---\nid: 1\ntitle: N\n---\n");
        _tmp.WriteFile(".git/HEAD", "ref: refs/heads/main\n");
        _tmp.WriteProject("Zeta");
        _tmp.WriteFile("Zeta/.hidden/x.md", "");
        Directory.CreateDirectory(_tmp.Sub("Zeta", "Empty"));
        _tmp.WriteFile("Stray/Notes/0001-n.md", "---\nid: 1\ntitle: N\n---\n");

        var projects = await _store.LoadAllAsync();

        projects.Select(p => p.Name).Should().Equal([Project.DefaultName, "Alpha", "Zeta"], "a folder without _project.md is no project");
        var alpha = projects[1];
        alpha.IsDefault.Should().BeFalse();
        alpha.Description.Should().Be("Alpha project.\n");
        alpha.Created.Should().Be(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        alpha.Lists.Select(l => l.Name).Should().Equal("Bugs", "Notes", "Issues");

        var issues = alpha.Lists.Single(l => l.Name == "Issues");
        issues.Type.Should().Be(ListType.Issues);
        issues.Order.Should().Be(1);
        issues.NextId.Should().Be(10, "nextId 5 in _list.md is behind the highest file id 9");
        issues.Items.Select(i => i.Id).Should().Equal(2, 9, 1);
        issues.Items.Should().OnlyContain(i => ReferenceEquals(i.List, issues) && i.FilePath.StartsWith(issues.Path));

        var bugs = alpha.Lists.Single(l => l.Name == "Bugs");
        bugs.Type.Should().Be(ListType.Issues, "inferred from folder name");
        bugs.NextId.Should().Be(4);
        bugs.Items.Should().ContainSingle().Which.Title.Should().Be("Plain heading");

        projects[2].Lists.Select(l => l.Name).Should().Equal("Empty");
        projects[2].Lists[0].Type.Should().Be(ListType.Notes);
    }

    [Fact]
    public async Task LoadAll_skips_unparseable_item_and_logs()
    {
        var logger = new CapturingLogger<FileOrganizerStore>();
        var store = _tmp.NewStore(_time, logger);
        _tmp.WriteProject("P");
        _tmp.WriteFile("P/Notes/0001-good.md", "---\nid: 1\ntitle: Good\n---\n");
        _tmp.WriteFile("P/Notes/0002-bad.md", "---\ntitle: [unclosed\n---\n");

        var projects = await store.LoadAllAsync();

        var notes = projects.Single(p => p.Name == "P").Lists.Single();
        notes.Items.Select(i => i.Id).Should().Equal(1);
        logger.Errors.Should().ContainSingle(e => e.Contains("0002-bad.md"));
    }

    [Fact]
    public async Task LoadAll_tolerates_corrupt_metadata_files_and_logs()
    {
        var logger = new CapturingLogger<FileOrganizerStore>();
        var store = _tmp.NewStore(_time, logger);
        _tmp.WriteFile("P/_project.md", "---\ncreated: [unclosed\n---\n");
        _tmp.WriteFile("P/Tasks/_list.md", "---\ntype: [unclosed\n---\n");
        _tmp.WriteFile("P/Tasks/0003-t.md", "---\nid: 3\ntitle: T\n---\n");

        var projects = await store.LoadAllAsync();

        var p = projects.Single(x => x.Name == "P");
        p.Created.Should().Be(default, "unreadable project metadata is replaced by defaults");
        var tasks = p.Lists.Single();
        tasks.Type.Should().Be(ListType.Tasks, "the type is inferred from the folder name");
        tasks.Items.Select(i => i.Id).Should().Equal(3);
        tasks.NextId.Should().Be(4);
        logger.Errors.Should().HaveCount(2)
            .And.Contain(e => e.Contains("_project.md"))
            .And.Contain(e => e.Contains("_list.md"));
    }

    [Fact]
    public async Task Existing_default_project_is_recognized_by_folder_name()
    {
        Directory.CreateDirectory(_tmp.Sub(Project.DefaultName));

        var projects = await _store.LoadAllAsync();

        var def = projects.Single();
        def.IsDefault.Should().BeTrue();
        File.Exists(_tmp.Sub(Project.DefaultName, "_project.md")).Should().BeTrue("metadata is added when missing");
        def.Lists.Should().BeEmpty("only a brand-new data folder gets the default Notes list");
    }

    [Fact]
    public async Task LoadItem_reads_one_file_without_attaching()
    {
        var (_, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        _tmp.WriteFile("P/Notes/0042-external.md", "---\nid: 42\ntitle: External\n---\n\nhi\n");

        var item = await _store.LoadItemAsync(list, _tmp.Sub("P", "Notes", "0042-external.md"));

        item.Should().NotBeNull();
        item!.Id.Should().Be(42);
        item.List.Should().BeSameAs(list);
        list.Items.Should().BeEmpty();
        (await _store.LoadItemAsync(list, _tmp.Sub("P", "Notes", "0043-missing.md"))).Should().BeNull();
    }

    // ---------------------------------------------------------------- projects

    [Fact]
    public async Task CreateProject_writes_folder_and_metadata()
    {
        await _store.LoadAllAsync();

        var project = await _store.CreateProjectAsync("  My Project ");

        project.Name.Should().Be("My Project");
        project.Path.Should().Be(_tmp.Sub("My Project"));
        project.IsDefault.Should().BeFalse();
        project.Created.Should().Be(T0);
        _tmp.ReadFile("My Project/_project.md").Should().Be("---\ncreated: 2026-09-11T10:15:00+00:00\n---\n");
        _store.SelfWrites.IsSelfWrite(project.Path).Should().BeTrue();
        _store.SelfWrites.IsSelfWrite(_tmp.Sub("My Project", "_project.md")).Should().BeTrue();
    }

    [Theory]
    [InlineData("CON", "CON_")]
    [InlineData("trailing... ", "trailing")]
    [InlineData("_meta", "meta")]
    public async Task CreateProject_normalizes_edge_case_names(string input, string expected)
    {
        var project = await _store.CreateProjectAsync(input);

        project.Name.Should().Be(expected);
        Directory.Exists(_tmp.Sub(expected)).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a:b")]
    [InlineData(@"C:\evil")]
    public async Task CreateProject_rejects_invalid_names(string name)
    {
        var act = () => _store.CreateProjectAsync(name);

        await act.Should().ThrowAsync<ArgumentException>();
        Directory.EnumerateDirectories(_tmp.Path).Should().BeEmpty();
    }

    [Fact]
    public async Task CreateProject_rejects_duplicates_case_insensitively()
    {
        await _store.CreateProjectAsync("Alpha");

        var act = () => _store.CreateProjectAsync("alpha");

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*already exists*");
    }

    [Fact]
    public async Task RenameProject_moves_folder_and_rebases_child_paths()
    {
        var (project, list) = await NewProjectAndList("Old", "Notes", ListType.Notes);
        var item = await _store.CreateItemAsync(list, new Note { Title = "n" });

        await _store.RenameProjectAsync(project, "New");

        project.Name.Should().Be("New");
        project.Path.Should().Be(_tmp.Sub("New"));
        list.Path.Should().Be(_tmp.Sub("New", "Notes"));
        item.FilePath.Should().Be(_tmp.Sub("New", "Notes", "0001-n.md"));
        Directory.Exists(_tmp.Sub("Old")).Should().BeFalse();
        File.Exists(item.FilePath).Should().BeTrue();
        await AssertDiskMatchesModel(project);
    }

    [Fact]
    public async Task RenameProject_allows_case_only_change()
    {
        var project = await _store.CreateProjectAsync("alpha");

        await _store.RenameProjectAsync(project, "Alpha");

        project.Name.Should().Be("Alpha");
        Directory.GetDirectories(_tmp.Path).Select(Path.GetFileName).Should().Equal("Alpha");
    }

    [Fact]
    public async Task RenameProject_to_same_name_is_noop_and_to_existing_throws()
    {
        var a = await _store.CreateProjectAsync("A");
        await _store.CreateProjectAsync("B");

        await _store.RenameProjectAsync(a, "A");
        a.Path.Should().Be(_tmp.Sub("A"));

        var act = () => _store.RenameProjectAsync(a, "B");
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Default_project_cannot_be_renamed_or_deleted()
    {
        var def = (await _store.LoadAllAsync()).Single();

        await ((Func<Task>)(() => _store.RenameProjectAsync(def, "Other"))).Should().ThrowAsync<InvalidOperationException>();
        await ((Func<Task>)(() => _store.DeleteProjectAsync(def))).Should().ThrowAsync<InvalidOperationException>();
        Directory.Exists(def.Path).Should().BeTrue();
    }

    [Fact]
    public async Task DeleteProject_removes_folder()
    {
        var (project, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        await _store.CreateItemAsync(list, new Note { Title = "n" });

        await _store.DeleteProjectAsync(project);

        Directory.Exists(project.Path).Should().BeFalse();
        _store.SelfWrites.IsSelfWrite(project.Path).Should().BeTrue();
    }

    // ---------------------------------------------------------------- lists

    [Fact]
    public async Task CreateList_writes_folder_and_metadata_with_incrementing_order()
    {
        var project = await _store.CreateProjectAsync("P");

        var issues = await _store.CreateListAsync(project, "Issues", ListType.Issues);
        var tasks = await _store.CreateListAsync(project, "Tasks", ListType.Tasks);

        issues.Order.Should().Be(0);
        tasks.Order.Should().Be(10);
        issues.Project.Should().BeSameAs(project);
        project.Lists.Should().Equal(issues, tasks);
        _tmp.ReadFile("P/Issues/_list.md").Should().Be("---\ntype: issues\nnextId: 1\norder: 0\ncreated: 2026-09-11T10:15:00+00:00\n---\n");
        _tmp.ReadFile("P/Tasks/_list.md").Should().Contain("type: tasks\n").And.Contain("order: 10\n");
    }

    [Fact]
    public async Task NextListName_is_the_type_name_numbered_past_existing_lists_and_folders()
    {
        var project = await _store.CreateProjectAsync("P");
        _store.NextListName(project, ListType.Notes).Should().Be("Notes");
        _store.NextListName(project, ListType.Issues).Should().Be("Issues");

        await _store.CreateListAsync(project, "notes", ListType.Notes);
        _store.NextListName(project, ListType.Notes).Should().Be("Notes 2", "names compare case-insensitively");

        await _store.CreateListAsync(project, "Notes 2", ListType.Notes);
        Directory.CreateDirectory(_tmp.Sub("P", "Notes 3")); // a folder the store has not loaded counts too
        _store.NextListName(project, ListType.Notes).Should().Be("Notes 4");
        _store.NextListName(project, ListType.Tasks).Should().Be("Tasks");

        var created = await _store.CreateListAsync(project, _store.NextListName(project, ListType.Notes), ListType.Notes);
        created.Name.Should().Be("Notes 4");
        created.Path.Should().Be(_tmp.Sub("P", "Notes 4"));
    }

    [Fact]
    public async Task CreateList_rejects_duplicates_and_invalid_names()
    {
        var project = await _store.CreateProjectAsync("P");
        await _store.CreateListAsync(project, "Notes", ListType.Notes);

        await ((Func<Task>)(() => _store.CreateListAsync(project, "notes", ListType.Notes))).Should().ThrowAsync<InvalidOperationException>();
        await ((Func<Task>)(() => _store.CreateListAsync(project, "../x", ListType.Notes))).Should().ThrowAsync<ArgumentException>();
        project.Lists.Should().HaveCount(1);
    }

    [Fact]
    public async Task RenameList_moves_folder_and_rebases_items()
    {
        var (project, list) = await NewProjectAndList("P", "Old", ListType.Issues);
        var item = await _store.CreateItemAsync(list, new Issue { Title = "x" });

        await _store.RenameListAsync(list, "New");

        list.Name.Should().Be("New");
        list.Path.Should().Be(_tmp.Sub("P", "New"));
        item.FilePath.Should().Be(_tmp.Sub("P", "New", "0001-x.md"));
        Directory.Exists(_tmp.Sub("P", "Old")).Should().BeFalse();

        // ids continue after the rename
        var next = await _store.CreateItemAsync(list, new Issue { Title = "y" });
        next.Id.Should().Be(2);
        await AssertDiskMatchesModel(project);
    }

    [Fact]
    public async Task RenameList_to_same_name_is_noop_and_to_existing_throws()
    {
        var project = await _store.CreateProjectAsync("P");
        var issues = await _store.CreateListAsync(project, "Issues", ListType.Issues);
        await _store.CreateListAsync(project, "Notes", ListType.Notes);
        DateTime before = Directory.GetLastWriteTimeUtc(issues.Path);

        await _store.RenameListAsync(issues, "Issues");
        await _store.RenameListAsync(issues, " Issues ");
        var act = () => _store.RenameListAsync(issues, "notes");

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*'notes'*");
        issues.Name.Should().Be("Issues");
        Directory.GetLastWriteTimeUtc(issues.Path).Should().Be(before);
        project.Lists.Select(l => l.Name).Should().Equal("Issues", "Notes");
    }

    [Fact]
    public async Task DeleteList_removes_folder_and_detaches()
    {
        var (project, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        var item = await _store.CreateItemAsync(list, new Note { Title = "n" });

        await _store.DeleteListAsync(list);

        Directory.Exists(list.Path).Should().BeFalse();
        project.Lists.Should().BeEmpty();
        item.List.Should().BeNull();
    }

    [Fact]
    public async Task MoveList_moves_the_folder_keeps_ids_and_appends_to_the_target_order()
    {
        var (a, bugs) = await NewProjectAndList("A", "Bugs", ListType.Issues);
        var b = await _store.CreateProjectAsync("B");
        var existing = await _store.CreateListAsync(b, "Notes", ListType.Notes);
        var one = await _store.CreateItemAsync(bugs, new Issue { Title = "One" });
        var two = await _store.CreateItemAsync(bugs, new Issue { Title = "Two" });
        _tmp.WriteFile("A/Bugs/_list.md", "---\ntype: issues\nnextId: 3\norder: 0\ncreated: 2026-01-01T00:00:00+00:00\ncolor: red\n---\n\nBug list.\n");

        await _store.MoveListAsync(bugs, b);

        bugs.Project.Should().BeSameAs(b);
        bugs.Path.Should().Be(_tmp.Sub("B", "Bugs"));
        bugs.Order.Should().Be(existing.Order + ManualOrder.Step);
        a.Lists.Should().BeEmpty();
        b.Lists.Should().Equal(existing, bugs);
        bugs.Items.Should().Equal(one, two);
        (one.Id, two.Id).Should().Be((1, 2));
        one.FilePath.Should().Be(_tmp.Sub("B", "Bugs", "0001-one.md"));
        one.List.Should().BeSameAs(bugs);
        Directory.Exists(_tmp.Sub("A", "Bugs")).Should().BeFalse();
        _tmp.ReadFile("B/Bugs/_list.md").Should().Be(
            "---\ntype: issues\nnextId: 3\norder: 10\ncreated: 2026-01-01T00:00:00+00:00\ncolor: red\n---\n\nBug list.\n");
        await AssertDiskMatchesModel(a);
        await AssertDiskMatchesModel(b);

        // a third item continues the id sequence in the new place
        var three = await _store.CreateItemAsync(bugs, new Issue { Title = "Three" });
        three.Id.Should().Be(3);
        three.FilePath.Should().Be(_tmp.Sub("B", "Bugs", "0003-three.md"));
    }

    [Fact]
    public async Task MoveList_rejects_a_name_clash_and_ignores_the_same_project()
    {
        var (a, notes) = await NewProjectAndList("A", "Notes", ListType.Notes);
        var (b, _) = await NewProjectAndList("B", "Notes", ListType.Notes);

        await ((Func<Task>)(() => _store.MoveListAsync(notes, b))).Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already exists*");
        notes.Project.Should().BeSameAs(a);
        Directory.Exists(_tmp.Sub("A", "Notes")).Should().BeTrue();

        await _store.MoveListAsync(notes, a);
        a.Lists.Should().Equal(notes);
    }

    [Fact]
    public async Task ReorderLists_rewrites_only_changed_metadata_and_keeps_extra_fields()
    {
        var p = await _store.CreateProjectAsync("P");
        var x = await _store.CreateListAsync(p, "X", ListType.Notes);
        var y = await _store.CreateListAsync(p, "Y", ListType.Notes);
        var z = await _store.CreateListAsync(p, "Z", ListType.Notes);
        _tmp.WriteFile("P/Z/_list.md", "---\ntype: notes\nnextId: 1\norder: 20\ncreated: 2026-09-11T10:15:00+00:00\ncolor: blue\n---\n\nZ list.\n");
        var stamps = p.Lists.ToDictionary(l => l.Name, l => File.GetLastWriteTimeUtc(Path.Combine(l.Path, ItemList.MetadataFileName)));
        await Task.Delay(30);

        await _store.ReorderListsAsync(p, [x, z, y]);

        p.Lists.Should().Equal(x, z, y);
        (x.Order, z.Order, y.Order).Should().Be((0, 5, 10));
        File.GetLastWriteTimeUtc(Path.Combine(x.Path, ItemList.MetadataFileName)).Should().Be(stamps["X"]);
        File.GetLastWriteTimeUtc(Path.Combine(y.Path, ItemList.MetadataFileName)).Should().Be(stamps["Y"]);
        _tmp.ReadFile("P/Z/_list.md").Should().Be("---\ntype: notes\nnextId: 1\norder: 5\ncreated: 2026-09-11T10:15:00+00:00\ncolor: blue\n---\n\nZ list.\n");
        await AssertDiskMatchesModel(p);

        var other = await _store.CreateProjectAsync("Other");
        var foreign = await _store.CreateListAsync(other, "F", ListType.Notes);
        await ((Func<Task>)(() => _store.ReorderListsAsync(p, [foreign]))).Should().ThrowAsync<ArgumentException>();
    }

    // ---------------------------------------------------------------- items

    [Fact]
    public async Task CreateItem_assigns_sequential_ids_and_writes_canonical_file()
    {
        var (_, list) = await NewProjectAndList("P", "Issues", ListType.Issues);
        _time.Advance(TimeSpan.FromMinutes(5));

        var first = await _store.CreateItemAsync(list, new Issue { Title = "Crash on start", Priority = Priority.High, Labels = ["ui"], Body = "Steps\n" });
        _time.Advance(TimeSpan.FromMinutes(1));
        var second = await _store.CreateItemAsync(list, new Issue { Title = "Second" });

        first.Id.Should().Be(1);
        second.Id.Should().Be(2);
        first.Order.Should().Be(0);
        second.Order.Should().Be(10, "new items leave gaps for later reordering");
        first.List.Should().BeSameAs(list);
        first.Created.Should().Be(T0 + TimeSpan.FromMinutes(5));
        first.Updated.Should().Be(first.Created);
        first.FilePath.Should().Be(_tmp.Sub("P", "Issues", "0001-crash-on-start.md"));
        list.Items.Should().Equal(first, second);
        list.NextId.Should().Be(3);

        _tmp.ReadFile("P/Issues/0001-crash-on-start.md").Should().Be(
            "---\nid: 1\ntitle: Crash on start\nstatus: planned\npriority: high\nlabels: [ui]\ntags: []\norder: 0\n" +
            "created: 2026-09-11T10:20:00+00:00\nupdated: 2026-09-11T10:20:00+00:00\n---\n\nSteps\n");
        _tmp.ReadFile("P/Issues/_list.md").Should().Contain("nextId: 3\n");
        Directory.EnumerateFiles(list.Path, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task CreateItem_preserves_list_description_when_bumping_nextId()
    {
        var (_, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        _tmp.WriteFile("P/Notes/_list.md", "---\ntype: notes\nnextId: 1\norder: 0\ncreated: 2026-01-01T00:00:00+00:00\ncolor: red\n---\n\nMy notes.\n");

        await _store.CreateItemAsync(list, new Note { Title = "n" });

        _tmp.ReadFile("P/Notes/_list.md").Should().Be(
            "---\ntype: notes\nnextId: 2\norder: 0\ncreated: 2026-01-01T00:00:00+00:00\ncolor: red\n---\n\nMy notes.\n");
    }

    [Fact]
    public async Task CreateItem_infers_next_id_from_files_when_list_metadata_is_missing()
    {
        _tmp.WriteProject("P");
        _tmp.WriteFile("P/Tasks/0007-existing.md", "---\nid: 7\ntitle: Existing\n---\n");
        var project = (await _store.LoadAllAsync()).Single(p => p.Name == "P");
        var list = project.Lists.Single();
        File.Exists(_tmp.Sub("P", "Tasks", "_list.md")).Should().BeFalse();

        var item = await _store.CreateItemAsync(list, new TaskItem { Title = "New" });

        item.Id.Should().Be(8);
        list.Type.Should().Be(ListType.Tasks);
        _tmp.ReadFile("P/Tasks/_list.md").Should().StartWith("---\ntype: tasks\nnextId: 9\n");
    }

    [Fact]
    public async Task CreateItem_never_reuses_an_id_that_appeared_on_disk_externally()
    {
        var (_, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        _tmp.WriteFile("P/Notes/0005-dropped-in.md", "---\nid: 5\ntitle: Dropped in\n---\n");

        var item = await _store.CreateItemAsync(list, new Note { Title = "n" });

        item.Id.Should().Be(6);
    }

    [Fact]
    public async Task CreateItem_converts_template_of_another_type()
    {
        var (_, tasks) = await NewProjectAndList("P", "Tasks", ListType.Tasks);

        var created = await _store.CreateItemAsync(tasks, new Issue { Title = "From issue", Status = IssueStatus.Closed, Labels = ["x"] });

        var task = created.Should().BeOfType<TaskItem>().Subject;
        task.Done.Should().BeTrue();
        task.Tags.Should().Equal("x");
        _tmp.ReadFile("P/Tasks/0001-from-issue.md").Should().Contain("done: true\n");
    }

    [Fact]
    public async Task Concurrent_creates_never_produce_duplicate_ids()
    {
        var (_, list) = await NewProjectAndList("P", "Issues", ListType.Issues);

        var items = await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(i => Task.Run(() => _store.CreateItemAsync(list, new Issue { Title = $"Issue {i}" }))));

        items.Select(i => i.Id).OrderBy(i => i).Should().Equal(Enumerable.Range(1, 100));
        items.Select(i => i.Order).Should().OnlyHaveUniqueItems();
        list.Items.Should().HaveCount(100);
        list.NextId.Should().Be(101);
        _tmp.ReadFile("P/Issues/_list.md").Should().Contain("nextId: 101\n");
        Directory.EnumerateFiles(list.Path, "*.md").Count(f => !Path.GetFileName(f).StartsWith('_')).Should().Be(100);
        Directory.EnumerateFiles(list.Path, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task SaveItem_rewrites_content_and_bumps_updated_only()
    {
        var (_, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        var note = await _store.CreateItemAsync(list, new Note { Title = "n", Body = "v1\n" });
        _time.Advance(TimeSpan.FromHours(1));

        note.Body = "v2\n";
        note.Tags.Add("t");
        await _store.SaveItemAsync(note);

        note.Created.Should().Be(T0);
        note.Updated.Should().Be(T0 + TimeSpan.FromHours(1));
        _tmp.ReadFile("P/Notes/0001-n.md").Should().Be(
            "---\nid: 1\ntitle: n\ntags: [t]\norder: 0\ncreated: 2026-09-11T10:15:00+00:00\nupdated: 2026-09-11T11:15:00+00:00\n---\n\nv2\n");
        Directory.EnumerateFiles(list.Path, "*.tmp").Should().BeEmpty();
    }

    [Fact]
    public async Task SaveItem_renames_file_when_title_changes_and_keeps_id()
    {
        var (project, list) = await NewProjectAndList("P", "Issues", ListType.Issues);
        var issue = await _store.CreateItemAsync(list, new Issue { Title = "Old title" });
        string oldPath = issue.FilePath;

        issue.Title = "New title";
        await _store.SaveItemAsync(issue);

        issue.Id.Should().Be(1);
        issue.FilePath.Should().Be(_tmp.Sub("P", "Issues", "0001-new-title.md"));
        File.Exists(oldPath).Should().BeFalse();
        File.Exists(issue.FilePath).Should().BeTrue();
        _store.SelfWrites.IsSelfWrite(oldPath).Should().BeTrue();
        _store.SelfWrites.IsSelfWrite(issue.FilePath).Should().BeTrue();
        await AssertDiskMatchesModel(project);
    }

    [Fact]
    public async Task SaveItem_refuses_to_rename_over_a_foreign_file()
    {
        var (_, list) = await NewProjectAndList("P", "Issues", ListType.Issues);
        var issue = await _store.CreateItemAsync(list, new Issue { Title = "Old" });
        _tmp.WriteFile("P/Issues/0001-new.md", "---\nid: 1\ntitle: Someone else\n---\n");

        issue.Title = "New";
        var act = () => _store.SaveItemAsync(issue);

        await act.Should().ThrowAsync<IOException>().WithMessage("*already exists*");
        issue.FilePath.Should().Be(_tmp.Sub("P", "Issues", "0001-old.md"));
        _tmp.ReadFile("P/Issues/0001-old.md").Should().Contain("title: Old");
        _tmp.ReadFile("P/Issues/0001-new.md").Should().Contain("title: Someone else");
    }

    [Fact]
    public async Task SaveItem_preserves_crlf_and_unknown_keys()
    {
        var (_, list) = await NewProjectAndList("P", "Issues", ListType.Issues);
        _tmp.WriteFile("P/Issues/0001-x.md", "---\r\nid: 1\r\ntitle: x\r\nassignee: alice\r\n---\r\n\r\nbody\r\n");
        var issue = (await _store.LoadItemAsync(list, _tmp.Sub("P", "Issues", "0001-x.md")))!;
        list.Items.Add(issue);

        issue.Body = "changed\n";
        await _store.SaveItemAsync(issue);

        string text = _tmp.ReadFile("P/Issues/0001-x.md");
        text.Should().Contain("\r\n").And.NotContain("\n\n\n");
        text.Should().Contain("assignee: alice\r\n");
        text.Should().EndWith("---\r\n\r\nchanged\r\n");
    }

    [Fact]
    public async Task SaveItem_requires_an_attached_created_item()
    {
        await ((Func<Task>)(() => _store.SaveItemAsync(new Note { Title = "n" }))).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task DeleteItem_removes_file_and_detaches()
    {
        var (_, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        var a = await _store.CreateItemAsync(list, new Note { Title = "a" });
        var b = await _store.CreateItemAsync(list, new Note { Title = "b" });
        string path = a.FilePath;

        await _store.DeleteItemAsync(a);

        File.Exists(path).Should().BeFalse();
        list.Items.Should().Equal(b);
        a.List.Should().BeNull();
        a.FilePath.Should().BeEmpty();
        _store.SelfWrites.IsSelfWrite(path).Should().BeTrue();

        var next = await _store.CreateItemAsync(list, new Note { Title = "c" });
        next.Id.Should().Be(3, "deleted ids are not reused");
    }

    [Fact]
    public async Task MoveItem_between_same_type_lists_assigns_new_id_and_keeps_content()
    {
        var (project, source) = await NewProjectAndList("P", "Bugs", ListType.Issues);
        var target = await _store.CreateListAsync(project, "Backlog", ListType.Issues);
        await _store.CreateItemAsync(target, new Issue { Title = "already there" });
        var issue = await _store.CreateItemAsync(source, new Issue { Title = "Move me", Body = "body\n", Status = IssueStatus.InProgress, Labels = ["l"] });
        string oldPath = issue.FilePath;
        _time.Advance(TimeSpan.FromMinutes(1));

        var moved = await _store.MoveItemAsync(issue, target);

        moved.Should().NotBeSameAs(issue).And.BeOfType<Issue>();
        moved.Id.Should().Be(2);
        moved.List.Should().BeSameAs(target);
        moved.Created.Should().Be(T0, "creation time survives a move");
        moved.Updated.Should().Be(T0 + TimeSpan.FromMinutes(1));
        ((Issue)moved).Status.Should().Be(IssueStatus.InProgress);
        ((Issue)moved).Labels.Should().Equal("l");
        moved.Body.Should().Be("body\n");
        moved.FilePath.Should().Be(_tmp.Sub("P", "Backlog", "0002-move-me.md"));
        File.Exists(oldPath).Should().BeFalse();
        source.Items.Should().BeEmpty();
        target.Items.Select(i => i.Id).Should().Equal(1, 2);
        issue.List.Should().BeNull();
        await AssertDiskMatchesModel(project);
    }

    [Fact]
    public async Task MoveItem_across_types_converts_fields()
    {
        var (project, issues) = await NewProjectAndList("P", "Issues", ListType.Issues);
        var tasks = await _store.CreateListAsync(project, "Tasks", ListType.Tasks);
        var issue = await _store.CreateItemAsync(issues, new Issue { Title = "Fix", Status = IssueStatus.Resolved, Priority = Priority.Critical, Labels = ["ui"], Tags = ["v1"] });

        var task = (await _store.MoveItemAsync(issue, tasks)).Should().BeOfType<TaskItem>().Subject;

        task.Done.Should().BeTrue();
        task.Priority.Should().Be(Priority.Critical);
        task.Tags.Should().Equal("v1", "ui");
        _tmp.ReadFile("P/Tasks/0001-fix.md").Should().Contain("done: true\n").And.Contain("priority: critical\n").And.NotContain("status:");

        task.ParentId = 99;
        var back = (await _store.MoveItemAsync(task, issues)).Should().BeOfType<Issue>().Subject;
        back.Id.Should().Be(2);
        back.Status.Should().Be(IssueStatus.Closed);
        _tmp.ReadFile("P/Issues/0002-fix.md").Should().NotContain("parent:");
        await AssertDiskMatchesModel(project);
    }

    [Fact]
    public async Task MoveItem_to_its_own_list_is_a_noop()
    {
        var (_, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        var note = await _store.CreateItemAsync(list, new Note { Title = "n" });

        var result = await _store.MoveItemAsync(note, list);

        result.Should().BeSameAs(note);
        note.Id.Should().Be(1);
        list.Items.Should().Equal(note);
    }

    [Fact]
    public async Task MoveItem_across_projects()
    {
        var (_, source) = await NewProjectAndList("A", "Notes", ListType.Notes);
        var (_, target) = await NewProjectAndList("B", "Notes", ListType.Notes);
        var note = await _store.CreateItemAsync(source, new Note { Title = "n" });

        var moved = await _store.MoveItemAsync(note, target);

        moved.FilePath.Should().Be(_tmp.Sub("B", "Notes", "0001-n.md"));
        Directory.EnumerateFiles(source.Path, "0*.md").Should().BeEmpty();
    }

    [Fact]
    public async Task Reorder_writes_only_changed_files_and_does_not_bump_updated()
    {
        var (project, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        var a = await _store.CreateItemAsync(list, new Note { Title = "a" });
        var b = await _store.CreateItemAsync(list, new Note { Title = "b" });
        var c = await _store.CreateItemAsync(list, new Note { Title = "c" });
        var before = list.Items.ToDictionary(i => i.Id, i => File.GetLastWriteTimeUtc(i.FilePath));
        await Task.Delay(30); // make sure a rewrite would be observable
        _time.Advance(TimeSpan.FromHours(1));

        // c (order 20) goes first: there is no room below a's 0, so everything is renumbered in steps of 10
        await _store.ReorderAsync(list, [c, a, b]);

        list.Items.Should().Equal(c, a, b);
        (c.Order, a.Order, b.Order).Should().Be((0, 10, 20));
        a.Updated.Should().Be(T0);
        File.GetLastWriteTimeUtc(a.FilePath).Should().BeAfter(before[a.Id]);
        File.GetLastWriteTimeUtc(b.FilePath).Should().BeAfter(before[b.Id]);
        File.GetLastWriteTimeUtc(c.FilePath).Should().BeAfter(before[c.Id]);
        _tmp.ReadFile("P/Notes/0003-c.md").Should().Contain("order: 0\n").And.Contain("updated: 2026-09-11T10:15:00+00:00\n");

        // second pass: b slips into the gap between c and a, so only b's file is rewritten
        var stamps = list.Items.ToDictionary(i => i.Id, i => File.GetLastWriteTimeUtc(i.FilePath));
        await Task.Delay(30);
        await _store.ReorderAsync(list, [c, b, a]);

        list.Items.Should().Equal(c, b, a);
        (c.Order, b.Order, a.Order).Should().Be((0, 5, 10));
        File.GetLastWriteTimeUtc(c.FilePath).Should().Be(stamps[c.Id]);
        File.GetLastWriteTimeUtc(a.FilePath).Should().Be(stamps[a.Id]);
        File.GetLastWriteTimeUtc(b.FilePath).Should().BeAfter(stamps[b.Id]);
        await AssertDiskMatchesModel(project);

        // a fresh load sees the same order
        var reloaded = await _tmp.NewStore(_time).LoadListAsync(project, list.Path);
        reloaded!.Items.Select(i => i.Title).Should().Equal("c", "b", "a");
    }

    [Fact]
    public async Task Reorder_appends_omitted_items_and_rejects_foreign_ones()
    {
        var (project, list) = await NewProjectAndList("P", "Notes", ListType.Notes);
        var other = await _store.CreateListAsync(project, "Other", ListType.Notes);
        var a = await _store.CreateItemAsync(list, new Note { Title = "a" });
        var b = await _store.CreateItemAsync(list, new Note { Title = "b" });
        var c = await _store.CreateItemAsync(list, new Note { Title = "c" });
        var foreign = await _store.CreateItemAsync(other, new Note { Title = "x" });

        await _store.ReorderAsync(list, [c]);
        list.Items.Should().Equal(c, a, b);

        await ((Func<Task>)(() => _store.ReorderAsync(list, [foreign]))).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Model_and_disk_agree_after_a_mixed_sequence_of_operations()
    {
        var projects = (await _store.LoadAllAsync()).ToList();
        var p = await _store.CreateProjectAsync("Work");
        projects.Add(p);
        var issues = await _store.CreateListAsync(p, "Issues", ListType.Issues);
        var tasks = await _store.CreateListAsync(p, "Tasks", ListType.Tasks);
        var i1 = await _store.CreateItemAsync(issues, new Issue { Title = "One" });
        var i2 = await _store.CreateItemAsync(issues, new Issue { Title = "Two" });
        await _store.CreateItemAsync(tasks, new TaskItem { Title = "Milestone", IsMilestone = true });
        i1.Title = "One renamed";
        await _store.SaveItemAsync(i1);
        await _store.MoveItemAsync(i2, tasks);
        await _store.ReorderAsync(issues, issues.Items.Reverse().ToList());
        await _store.RenameListAsync(tasks, "Plan");
        await _store.RenameProjectAsync(p, "Work 2");
        var extra = await _store.CreateListAsync(p, "Scratch", ListType.Notes);
        await _store.DeleteListAsync(extra);

        foreach (var project in projects)
        {
            await AssertDiskMatchesModel(project);
        }

        Directory.EnumerateFiles(_tmp.Path, "*.tmp", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task RecycleBin_deleter_removes_file_from_folder()
    {
        var store = new FileOrganizerStore(_tmp.Path, timeProvider: _time);
        var project = await store.CreateProjectAsync("P");
        var list = await store.CreateListAsync(project, "Notes", ListType.Notes);
        var note = await store.CreateItemAsync(list, new Note { Title = "recycle me" });
        string path = note.FilePath;

        await store.DeleteItemAsync(note);

        File.Exists(path).Should().BeFalse();
    }

    // ---------------------------------------------------------------- helpers

    private async Task<(Project Project, ItemList List)> NewProjectAndList(string project, string list, ListType type)
    {
        var p = await _store.CreateProjectAsync(project);
        var l = await _store.CreateListAsync(p, list, type);
        return (p, l);
    }

    /// <summary>Reloads the project with a fresh store and compares its structure with the in-memory graph.</summary>
    private async Task AssertDiskMatchesModel(Project project)
    {
        var reloaded = await _tmp.NewStore(_time).LoadProjectAsync(project.Path);

        reloaded.Should().NotBeNull();
        Snapshot(reloaded!).Should().Be(Snapshot(project));
    }

    private static string Snapshot(Project p)
    {
        var sb = new StringBuilder();
        sb.Append(p.Name).Append(" default=").Append(p.IsDefault).Append(" path=").Append(p.Path).Append('\n');
        foreach (var l in p.Lists.OrderBy(l => l.Order).ThenBy(l => l.Name))
        {
            sb.Append("  ").Append(l.Name).Append(' ').Append(l.Type).Append(" next=").Append(l.NextId)
              .Append(" order=").Append(l.Order).Append(" path=").Append(l.Path).Append('\n');
            foreach (var i in l.Items.OrderBy(i => i.Order).ThenBy(i => i.Id))
            {
                sb.Append("    ").Append(i.Id).Append(' ').Append(i.Title).Append(" order=").Append(i.Order)
                  .Append(" updated=").Append(i.Updated.ToString("O")).Append(" path=").Append(i.FilePath).Append('\n');
            }
        }

        return sb.ToString();
    }
}

/// <summary>Collects log messages by level.</summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Errors { get; } = [];

    public List<string> Warnings { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        string message = formatter(state, exception);
        if (logLevel >= LogLevel.Error)
        {
            Errors.Add(message);
        }
        else if (logLevel == LogLevel.Warning)
        {
            Warnings.Add(message);
        }
    }
}
