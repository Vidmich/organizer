using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

/// <summary>External changes applied through <see cref="IOrganizerRepository.SyncAsync"/> (what the watcher calls).</summary>
public sealed class RepositorySyncTests : IAsyncLifetime
{
    private readonly TempDataFolder _tmp = new();
    private readonly CapturingLogger<OrganizerRepository> _log = new();
    private readonly OrganizerRepository _repo;
    private readonly List<RepositoryChangedEventArgs> _events = [];
    private Project _work = null!;
    private ItemList _issues = null!;
    private Item _one = null!;

    public RepositorySyncTests()
    {
        _repo = new OrganizerRepository(_tmp.NewStore(), _log);
    }

    public async Task InitializeAsync()
    {
        await _repo.LoadAsync();
        _work = await _repo.CreateProjectAsync("Work");
        _issues = await _repo.CreateListAsync(_work, "Issues", ListType.Issues);
        _one = await _repo.CreateItemAsync(_issues, new Issue { Title = "One", Body = "first\n" });
        await _repo.CreateItemAsync(_issues, new Issue { Title = "Two" });
        _repo.Changed += (_, e) => _events.Add(e);
    }

    public Task DisposeAsync()
    {
        _tmp.Dispose();
        return Task.CompletedTask;
    }

    private Task Sync(params string[] relativePaths) => _repo.SyncAsync(relativePaths.Select(p => _tmp.Sub(p.Split('/'))).ToList());

    // ---------------------------------------------------------------- items

    [Fact]
    public async Task New_item_file_is_added()
    {
        _tmp.WriteFile("Work/Issues/0007-dropped-in.md", "---\nid: 7\ntitle: Dropped in\nstatus: open\n---\n");

        await Sync("Work/Issues/0007-dropped-in.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.ItemAdded);
        e.IsExternal.Should().BeTrue();
        e.Project.Should().BeSameAs(_work);
        e.List.Should().BeSameAs(_issues);
        e.Item!.Title.Should().Be("Dropped in");
        e.Item.List.Should().BeSameAs(_issues);
        _issues.Items.Should().Contain(e.Item);
        _issues.NextId.Should().Be(8, "an external id must never be reused");
    }

    [Fact]
    public async Task Modified_item_file_replaces_the_instance()
    {
        string path = _one.FilePath;
        File.WriteAllText(path, File.ReadAllText(path).Replace("first", "edited in Notepad"));

        await Sync("Work/Issues/0001-one.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.ItemChanged);
        e.IsExternal.Should().BeTrue();
        e.PreviousItem.Should().BeSameAs(_one);
        e.Item.Should().NotBeSameAs(_one);
        e.Item!.Body.Should().Be("edited in Notepad\n");
        _issues.Items.Should().Contain(e.Item).And.NotContain(_one);
        _issues.Items.Select(i => i.Id).Should().Equal(1, 2);
        _one.List.Should().BeSameAs(_issues, "a stale instance can still be saved");
    }

    [Fact]
    public async Task Unchanged_file_raises_nothing()
    {
        File.SetLastWriteTimeUtc(_one.FilePath, DateTime.UtcNow);

        await Sync("Work/Issues/0001-one.md");

        _events.Should().BeEmpty();
        _issues.Items.Should().Contain(_one);
    }

    [Fact]
    public async Task Deleted_item_file_removes_the_item()
    {
        File.Delete(_one.FilePath);

        await Sync("Work/Issues/0001-one.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.ItemRemoved);
        e.Item.Should().BeSameAs(_one);
        _issues.Items.Should().NotContain(_one);
        _one.List.Should().BeNull();
    }

    [Fact]
    public async Task Renamed_item_file_is_one_change_not_remove_plus_add()
    {
        string renamed = _tmp.Sub("Work", "Issues", "0001-one-renamed.md");
        File.Move(_one.FilePath, renamed);

        await Sync("Work/Issues/0001-one.md", "Work/Issues/0001-one-renamed.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.ItemChanged);
        e.PreviousItem.Should().BeSameAs(_one);
        e.Item!.FilePath.Should().Be(renamed);
        _issues.Items.Should().HaveCount(2);
    }

    [Fact]
    public async Task Unreadable_item_file_keeps_the_old_item_and_warns()
    {
        File.WriteAllText(_one.FilePath, "---\ntitle: [unclosed\n---\n");

        await Sync("Work/Issues/0001-one.md");

        _events.Should().ContainSingle().Which.Should().Match<RepositoryChangedEventArgs>(e => e.Kind == ChangeKind.UnreadableFilesChanged && e.Item == _one && e.IsExternal);
        _issues.Items.Should().Contain(_one);
        _log.Warnings.Should().ContainSingle().Which.Should().Contain("0001-one.md");
    }

    [Fact]
    public async Task Saving_a_stale_instance_takes_the_file_back()
    {
        File.WriteAllText(_one.FilePath, File.ReadAllText(_one.FilePath).Replace("first", "theirs"));
        await Sync("Work/Issues/0001-one.md");
        var theirs = _issues.Items.Single(i => i.Id == 1);
        theirs.Should().NotBeSameAs(_one);

        _one.Body = "mine\n";
        await _repo.SaveItemAsync(_one);

        _issues.Items.Should().Contain(_one).And.NotContain(theirs);
        theirs.List.Should().BeNull();
        _tmp.ReadFile("Work/Issues/0001-one.md").Should().EndWith("mine\n");
        _events.Last().Kind.Should().Be(ChangeKind.ItemChanged);
        _events.Last().IsExternal.Should().BeFalse();
    }

    [Fact]
    public async Task Item_in_an_unknown_list_loads_the_list()
    {
        _tmp.WriteFile("Work/Notes/0001-n.md", "---\nid: 1\ntitle: N\n---\n");

        await Sync("Work/Notes/0001-n.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.ListAdded);
        e.List!.Type.Should().Be(ListType.Notes);
        e.List.Items.Should().ContainSingle();
        _work.Lists.Should().Contain(e.List);
    }

    [Fact]
    public async Task Item_in_a_folder_that_is_no_project_is_ignored()
    {
        _tmp.WriteProject("Side");
        _tmp.WriteFile("Side/Tasks/0001-t.md", "---\nid: 1\ntitle: T\n---\n");

        await Sync("Side/Tasks/0001-t.md");

        _events.Should().BeEmpty("only the folders named in the list of projects are projects");
        _repo.Projects.Select(p => p.Name).Should().Equal(Project.DefaultName, "Work");
    }

    // ---------------------------------------------------------------- lists

    [Fact]
    public async Task New_list_folder_is_added_in_order()
    {
        _tmp.WriteFile("Work/Backlog/_list.md", "---\ntype: tasks\nnextId: 1\norder: -1\n---\n");

        await Sync("Work/Backlog");

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.ListAdded);
        _work.Lists.Select(l => l.Name).Should().Equal("Backlog", "Issues");
    }

    [Fact]
    public async Task Deleted_list_folder_removes_the_list_and_detaches_items()
    {
        Directory.Delete(_issues.Path, recursive: true);

        await Sync("Work/Issues");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.ListRemoved);
        e.List.Should().BeSameAs(_issues);
        _work.Lists.Should().BeEmpty();
        _one.List.Should().BeNull();
    }

    // ---------------------------------------------------------------- folders of notes lists

    [Fact]
    public async Task New_note_folder_with_a_file_reloads_the_list_and_files_the_note_in_it()
    {
        var notes = await _repo.CreateListAsync(_work, "Notes", ListType.Notes);
        _events.Clear();
        _tmp.WriteFile("Work/Notes/Recipes/Sweet/0004-pancakes.md", "---\nid: 4\ntitle: Pancakes\n---\n");

        // The watcher reports the new directories and the file; the deepest paths lose to the list reload.
        await Sync("Work/Notes/Recipes", "Work/Notes/Recipes/Sweet", "Work/Notes/Recipes/Sweet/0004-pancakes.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.StructureChanged);
        e.List.Should().BeSameAs(notes);
        var sweet = notes.FindFolder("Recipes/Sweet");
        sweet.Should().NotBeNull();
        notes.Items.Should().ContainSingle().Which.Folder.Should().BeSameAs(sweet);
        notes.NextId.Should().Be(5);
    }

    [Fact]
    public async Task Note_file_dropped_into_a_known_folder_is_one_item_change()
    {
        var notes = await _repo.CreateListAsync(_work, "Notes", ListType.Notes);
        var recipes = await _repo.CreateFolderAsync(notes, null, "Recipes");
        _events.Clear();
        _tmp.WriteFile("Work/Notes/Recipes/0004-soup.md", "---\nid: 4\ntitle: Soup\n---\n");

        await Sync("Work/Notes/Recipes/0004-soup.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.ItemAdded);
        e.Item!.Folder.Should().BeSameAs(recipes);
    }

    [Fact]
    public async Task Deleted_note_folder_reloads_the_list_and_detaches_its_notes()
    {
        var notes = await _repo.CreateListAsync(_work, "Notes", ListType.Notes);
        var recipes = await _repo.CreateFolderAsync(notes, null, "Recipes");
        var soup = await _repo.CreateItemAsync(notes, new Note { Title = "Soup", Folder = recipes });
        _events.Clear();
        Directory.Delete(recipes.Path, recursive: true);

        await Sync("Work/Notes/Recipes", "Work/Notes/Recipes/0001-soup.md");

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.StructureChanged);
        notes.Folders.Should().BeEmpty();
        soup.List.Should().BeNull();
    }

    [Fact]
    public async Task Folder_operations_raise_their_own_events()
    {
        var notes = await _repo.CreateListAsync(_work, "Notes", ListType.Notes);
        _events.Clear();

        var recipes = await _repo.CreateFolderAsync(notes, null, "Recipes");
        var archive = await _repo.CreateFolderAsync(notes, null, "Archive");
        await _repo.RenameFolderAsync(recipes, "Cooking");
        await _repo.RenameFolderAsync(recipes, "Cooking");
        await _repo.MoveFolderAsync(recipes, archive);
        await _repo.MoveFolderAsync(recipes, archive);
        recipes.Description = "d";
        await _repo.SaveFolderAsync(recipes);
        await _repo.DeleteFolderAsync(archive);

        _events.Select(e => e.Kind).Should().Equal(
            ChangeKind.FolderAdded, ChangeKind.FolderAdded, ChangeKind.FolderRenamed, ChangeKind.FolderMoved, ChangeKind.FolderChanged, ChangeKind.FolderRemoved);
        _events.All(e => ReferenceEquals(e.List, notes) && !e.IsExternal).Should().BeTrue();
        _events[2].PreviousName.Should().Be("Recipes");
        _events[3].Folder.Should().BeSameAs(recipes);
        _events[3].PreviousFolder.Should().BeNull();
        _events[5].Folder.Should().BeSameAs(archive);
        notes.Folders.Should().BeEmpty();
    }

    [Fact]
    public async Task List_metadata_change_reloads_the_list_in_place()
    {
        _tmp.WriteFile("Work/Issues/_list.md", "---\ntype: issues\nnextId: 50\norder: 3\n---\n");

        await Sync("Work/Issues/_list.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.StructureChanged);
        e.List.Should().BeSameAs(_issues);
        _issues.NextId.Should().Be(50);
        _issues.Order.Should().Be(3);
        _issues.Items.Should().Contain(_one, "unchanged items keep their instances");
    }

    [Fact]
    public async Task List_type_change_rebuilds_the_list()
    {
        _tmp.WriteFile("Work/Issues/_list.md", "---\ntype: tasks\nnextId: 3\n---\n");

        await Sync("Work/Issues/_list.md");

        _events.Select(e => e.Kind).Should().Equal(ChangeKind.ListRemoved, ChangeKind.ListAdded);
        var rebuilt = _events[1].List!;
        rebuilt.Type.Should().Be(ListType.Tasks);
        rebuilt.Items.Should().AllBeOfType<TaskItem>().And.HaveCount(2);
        _work.Lists.Should().Equal(rebuilt);
        _one.List.Should().BeNull();
    }

    [Fact]
    public async Task List_folder_reload_picks_up_every_kind_of_item_change_at_once()
    {
        File.WriteAllText(_one.FilePath, File.ReadAllText(_one.FilePath).Replace("first", "changed"));
        File.Delete(_tmp.Sub("Work", "Issues", "0002-two.md"));
        _tmp.WriteFile("Work/Issues/0003-three.md", "---\nid: 3\ntitle: Three\n---\n");

        await Sync("Work/Issues", "Work/Issues/0001-one.md", "Work/Issues/0002-two.md", "Work/Issues/0003-three.md");

        _events.Should().ContainSingle("the subtree reload swallows the item events").Which.Kind.Should().Be(ChangeKind.StructureChanged);
        _issues.Items.Select(i => i.Id).Should().Equal(1, 3);
        _issues.Items[0].Should().NotBeSameAs(_one);
        _issues.Items[0].Body.Should().Be("changed\n");
        _issues.NextId.Should().Be(4);
    }

    [Fact]
    public async Task List_case_only_rename_updates_the_name_in_place()
    {
        Directory.Move(_issues.Path, _tmp.Sub("Work", "ISSUES"));

        await Sync("Work/Issues", "Work/ISSUES");

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.StructureChanged);
        _issues.Name.Should().Be("ISSUES");
        _issues.Path.Should().Be(_tmp.Sub("Work", "ISSUES"));
        _one.FilePath.Should().StartWith(_issues.Path);
    }

    [Fact]
    public async Task List_rename_is_remove_plus_add()
    {
        Directory.Move(_issues.Path, _tmp.Sub("Work", "Bugs"));

        await Sync("Work/Issues", "Work/Bugs");

        _events.Select(e => e.Kind).Should().Equal(ChangeKind.ListAdded, ChangeKind.ListRemoved);
        _work.Lists.Select(l => l.Name).Should().Equal("Bugs");
        _work.Lists[0].Items.Should().HaveCount(2);
    }

    // ---------------------------------------------------------------- projects

    [Fact]
    public async Task A_folder_made_by_hand_is_no_project_until_one_of_its_name_is_created()
    {
        _tmp.WriteFile("Alpha/Ideas/0003-idea.md", "---\nid: 3\ntitle: Idea\n---\n");

        await Sync("Alpha");

        _events.Should().BeEmpty();
        _repo.Projects.Select(p => p.Name).Should().Equal(Project.DefaultName, "Work");

        var alpha = await _repo.CreateProjectAsync("Alpha");

        _repo.Projects.Select(p => p.Name).Should().Equal(Project.DefaultName, "Alpha", "Work");
        alpha.Lists.Should().ContainSingle().Which.Items.Should().ContainSingle().Which.Title.Should().Be("Idea");
        File.Exists(_tmp.Sub("Alpha", Project.MetadataFileName)).Should().BeTrue("the adopted folder gets its metadata");
    }

    [Fact]
    public async Task Deleted_project_folder_removes_the_project()
    {
        Directory.Delete(_work.Path, recursive: true);

        await Sync("Work");

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.ProjectRemoved);
        _repo.Projects.Should().NotContain(_work);
    }

    [Fact]
    public async Task Project_metadata_change_reloads_the_project_keeping_instances()
    {
        _tmp.WriteFile("Work/_project.md", "---\ncreated: 2026-01-01T00:00:00+00:00\n---\n\nAll the work.\n");

        await Sync("Work/_project.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.StructureChanged);
        e.Project.Should().BeSameAs(_work);
        e.List.Should().BeNull();
        _work.Description.Should().Be("All the work.\n");
        _work.Lists.Should().Equal(_issues);
        _issues.Items.Should().Contain(_one);
    }

    [Fact]
    public async Task Project_case_only_rename_updates_paths_down_the_tree()
    {
        Directory.Move(_work.Path, _tmp.Sub("WORK"));

        await Sync("Work", "WORK");

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.StructureChanged);
        _work.Name.Should().Be("WORK");
        _issues.Path.Should().Be(_tmp.Sub("WORK", "Issues"));
        _one.FilePath.Should().Be(_tmp.Sub("WORK", "Issues", "0001-one.md"));
    }

    [Fact]
    public async Task Deleted_default_project_triggers_a_full_reload_that_recreates_it()
    {
        Directory.Delete(_repo.DefaultProject!.Path, recursive: true);

        await Sync("No project", "Work/Issues/0001-one.md");

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.Reset);
        e.IsExternal.Should().BeTrue();
        _repo.DefaultProject.Should().NotBeNull();
        Directory.Exists(_tmp.Sub(Project.DefaultName)).Should().BeTrue();
        _repo.Projects.Should().NotContain(_work, "everything was rebuilt");
    }

    // ---------------------------------------------------------------- filtering

    [Fact]
    public async Task Ignored_and_unknown_paths_raise_nothing()
    {
        _tmp.WriteFile("Work/Issues/notes.txt", "x");
        _tmp.WriteFile("Work/Issues/0001-one.md.tmp", "x");
        _tmp.WriteFile(".git/HEAD", "x");
        _tmp.WriteFile("Work/readme.md", "x");

        await Sync("Work/Issues/notes.txt", "Work/Issues/0001-one.md.tmp", ".git/HEAD", "Work/readme.md", "Nope", "Work/Gone/0001-x.md");

        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task Sync_before_load_is_a_no_op()
    {
        using var other = new TempDataFolder();
        var repo = new OrganizerRepository(other.NewStore());
        int raised = 0;
        repo.Changed += (_, _) => raised++;
        other.WriteFile("P/Notes/0001-n.md", "---\nid: 1\ntitle: n\n---\n");

        await repo.SyncAsync([other.Sub("P")]);

        raised.Should().Be(0);
        repo.Projects.Should().BeEmpty();
    }

    [Fact]
    public async Task Sync_runs_under_the_same_gate_as_mutations()
    {
        _tmp.WriteFile("Work/Issues/0009-ext.md", "---\nid: 9\ntitle: Ext\n---\n");

        var tasks = Enumerable.Range(0, 20).Select(i => i % 2 == 0
            ? Sync("Work/Issues/0009-ext.md")
            : _repo.CreateItemAsync(_issues, new Issue { Title = $"i{i}" }));
        await Task.WhenAll(tasks);

        _issues.Items.Select(i => i.Id).Should().OnlyHaveUniqueItems();
        _issues.Items.Should().HaveCount(13);
        _events.Count(e => e.Kind == ChangeKind.ItemAdded && e.IsExternal).Should().Be(1);
    }
}
