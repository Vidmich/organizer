using System.Text.Json;
using Organizer.Core.Model;
using Organizer.Core.Search;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

/// <summary>The list of projects (<see cref="ProjectRegistry"/>) and archiving projects through the repository.</summary>
public sealed class ArchiveProjectsTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDataFolder _tmp = new();
    private readonly TestTimeProvider _time = new(T0);
    private readonly List<RepositoryChangedEventArgs> _events = [];
    private OrganizerRepository _repo = null!;
    private Project _work = null!;
    private ItemList _bugs = null!;

    private string RegistryPath => _tmp.Sub(ProjectRegistry.FileName);

    public async Task InitializeAsync()
    {
        _repo = new OrganizerRepository(_tmp.NewStore(_time));
        await _repo.LoadAsync();
        _work = await _repo.CreateProjectAsync("Work");
        _bugs = await _repo.CreateListAsync(_work, "Bugs", ListType.Issues);
        await _repo.CreateItemAsync(_bugs, new Issue { Title = "Zebra crash" });
        _repo.Changed += (_, e) => _events.Add(e);
    }

    public Task DisposeAsync()
    {
        _tmp.Dispose();
        return Task.CompletedTask;
    }

    private async Task<OrganizerRepository> Restart()
    {
        var repo = new OrganizerRepository(_tmp.NewStore(_time));
        await repo.LoadAsync();
        return repo;
    }

    private ProjectRegistryFile ReadRegistry() =>
        JsonSerializer.Deserialize(File.ReadAllText(RegistryPath), ProjectRegistryJsonContext.Default.ProjectRegistryFile)!;

    // ---------------------------------------------------------------- the registry file

    [Fact]
    public void The_registry_lists_the_projects_and_their_state()
    {
        ReadRegistry().Projects.Select(p => (p.Name, p.Archived)).Should().Equal((Project.DefaultName, false), ("Work", false));
        File.ReadAllText(RegistryPath).Should().NotContain("archivedAt", "an active project has no archive time");
    }

    [Fact]
    public async Task A_missing_registry_is_rebuilt_from_the_folders_with_project_metadata()
    {
        File.Delete(RegistryPath);
        _tmp.WriteProject("Copied");
        _tmp.WriteFile("Loose/Notes/0001-n.md", "---\nid: 1\ntitle: N\n---\n");

        var repo = await Restart();

        repo.Projects.Select(p => p.Name).Should().Equal(Project.DefaultName, "Copied", "Work");
        ReadRegistry().Projects.Select(p => p.Name).Should().Equal("Copied", Project.DefaultName, "Work");
    }

    [Fact]
    public async Task An_unreadable_registry_is_kept_as_a_backup_and_rebuilt()
    {
        File.WriteAllText(RegistryPath, "{ not json");

        var repo = await Restart();

        repo.Projects.Select(p => p.Name).Should().Equal(Project.DefaultName, "Work");
        File.ReadAllText(RegistryPath + ProjectRegistry.BackupSuffix).Should().Be("{ not json");
        ReadRegistry().Projects.Should().HaveCount(2);
    }

    [Fact]
    public async Task Only_the_projects_in_the_registry_are_loaded()
    {
        _tmp.WriteProject("Copied"); // has metadata, but the registry exists and does not name it
        File.WriteAllText(RegistryPath, """{ "version": 1, "projects": [ { "name": "Work" }, { "name": "Gone" } ] }""");

        var repo = await Restart();

        repo.Projects.Select(p => p.Name).Should().Equal([Project.DefaultName, "Work"], "the default project is always there, 'Copied' is not listed");
        ReadRegistry().Projects.Select(p => p.Name).Should().Equal([Project.DefaultName, "Work"], "'Gone' has no folder and is dropped");
    }

    [Fact]
    public async Task Renaming_and_deleting_a_project_update_the_registry()
    {
        Project home = await _repo.CreateProjectAsync("Home");

        await _repo.RenameProjectAsync(_work, "Job");
        await _repo.DeleteProjectAsync(home);

        ReadRegistry().Projects.Select(p => p.Name).Should().Equal("Job", Project.DefaultName);
        (await Restart()).Projects.Select(p => p.Name).Should().Equal(Project.DefaultName, "Job");
    }

    // ---------------------------------------------------------------- archiving

    [Fact]
    public async Task Archiving_puts_the_project_away_and_lists_it_with_its_time()
    {
        _time.Advance(TimeSpan.FromHours(2));

        ArchivedProject archived = await _repo.ArchiveProjectAsync(_work);

        archived.Should().Be(new ArchivedProject("Work", _work.Path, T0.AddHours(2)));
        _repo.Projects.Should().NotContain(_work);
        _repo.FindProject("Work").Should().BeNull();
        _repo.ArchivedProjects.Should().Equal(archived);
        _events.Select(e => e.Kind).Should().Equal(ChangeKind.ProjectRemoved, ChangeKind.ArchivedProjectsChanged);
        _events.Should().OnlyContain(e => ReferenceEquals(e.Project, _work));
        Directory.Exists(_work.Path).Should().BeTrue("the folder stays where it is");

        RegistryEntry entry = ReadRegistry().Projects.Single(p => p.Name == "Work");
        entry.Archived.Should().BeTrue();
        entry.ArchivedAt.Should().Be(T0.AddHours(2));
    }

    [Fact]
    public async Task An_archived_project_is_not_loaded_on_the_next_start()
    {
        await _repo.ArchiveProjectAsync(_work);
        _tmp.WriteFile("Work/Bugs/0009-broken.md", "---\ntitle: [unclosed\n---\n"); // would be reported if it were read

        var repo = await Restart();

        repo.Projects.Select(p => p.Name).Should().Equal(Project.DefaultName);
        repo.ArchivedProjects.Select(p => p.Name).Should().Equal("Work");
        repo.ArchivedProjects[0].ArchivedAt.Should().Be(T0);
        repo.Store.UnreadableFiles.Should().BeEmpty("nothing of the archived project was read");
    }

    [Fact]
    public async Task Archived_projects_are_listed_most_recent_first()
    {
        Project a = await _repo.CreateProjectAsync("Alpha");
        Project b = await _repo.CreateProjectAsync("Beta");

        await _repo.ArchiveProjectAsync(b);
        _time.Advance(TimeSpan.FromMinutes(1));
        await _repo.ArchiveProjectAsync(_work);
        _time.Advance(TimeSpan.FromMinutes(1));
        await _repo.ArchiveProjectAsync(a);

        _repo.ArchivedProjects.Select(p => p.Name).Should().Equal("Alpha", "Work", "Beta");
        (await Restart()).ArchivedProjects.Select(p => p.Name).Should().Equal("Alpha", "Work", "Beta");
    }

    [Fact]
    public async Task Unarchiving_loads_the_project_again()
    {
        ArchivedProject archived = await _repo.ArchiveProjectAsync(_work);
        _events.Clear();

        Project back = await _repo.UnarchiveProjectAsync(archived);

        back.Should().NotBeSameAs(_work, "the project is read from disk again");
        back.Name.Should().Be("Work");
        back.Lists.Should().ContainSingle().Which.Items.Should().ContainSingle().Which.Title.Should().Be("Zebra crash");
        _repo.Projects.Select(p => p.Name).Should().Equal(Project.DefaultName, "Work");
        _repo.ArchivedProjects.Should().BeEmpty();
        _events.Select(e => e.Kind).Should().Equal(ChangeKind.ProjectAdded, ChangeKind.ArchivedProjectsChanged);
        ReadRegistry().Projects.Single(p => p.Name == "Work").Archived.Should().BeFalse();
        (await Restart()).Projects.Select(p => p.Name).Should().Equal(Project.DefaultName, "Work");
    }

    [Fact]
    public async Task An_archived_project_is_hidden_from_the_search()
    {
        using var search = new SearchService(_repo);
        search.Search(SearchQuery.Parse("zebra")).Should().ContainSingle();

        ArchivedProject archived = await _repo.ArchiveProjectAsync(_work);

        search.Search(SearchQuery.Parse("zebra")).Should().BeEmpty();

        await _repo.UnarchiveProjectAsync(archived);

        search.Search(SearchQuery.Parse("zebra")).Should().ContainSingle();
    }

    [Fact]
    public async Task Changes_on_disk_inside_an_archived_project_are_ignored()
    {
        await _repo.ArchiveProjectAsync(_work);
        _events.Clear();
        _tmp.WriteFile("Work/Bugs/0002-new.md", "---\nid: 2\ntitle: New\n---\n");

        await _repo.SyncAsync([_tmp.Sub("Work", "Bugs", "0002-new.md"), _tmp.Sub("Work", "Bugs"), _tmp.Sub("Work")]);

        _events.Should().BeEmpty();
        _repo.Projects.Select(p => p.Name).Should().Equal(Project.DefaultName);
    }

    [Fact]
    public async Task The_default_project_cannot_be_archived()
    {
        Func<Task> act = () => _repo.ArchiveProjectAsync(_repo.DefaultProject!);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*cannot be archived*");
        _repo.Projects.Should().Contain(_repo.DefaultProject!);
        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task The_name_of_an_archived_project_is_taken()
    {
        await _repo.ArchiveProjectAsync(_work);
        Project home = await _repo.CreateProjectAsync("Home");

        Func<Task> create = () => _repo.CreateProjectAsync("Work");
        Func<Task> rename = () => _repo.RenameProjectAsync(home, "Work");

        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("*archived project named 'Work'*");
        await rename.Should().ThrowAsync<InvalidOperationException>().WithMessage("*archived project named 'Work'*");
    }

    [Fact]
    public async Task A_deleted_archived_folder_drops_out_on_the_next_start()
    {
        await _repo.ArchiveProjectAsync(_work);
        Directory.Delete(_work.Path, recursive: true);

        var repo = await Restart();

        repo.ArchivedProjects.Should().BeEmpty();
        ReadRegistry().Projects.Select(p => p.Name).Should().Equal(Project.DefaultName);
    }

    [Fact]
    public async Task A_project_folder_deleted_on_disk_leaves_the_registry()
    {
        Directory.Delete(_work.Path, recursive: true);

        await _repo.SyncAsync([_work.Path]);

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.ProjectRemoved);
        ReadRegistry().Projects.Select(p => p.Name).Should().Equal(Project.DefaultName);

        Directory.CreateDirectory(_work.Path); // put back by hand: not a project until one of its name is created
        await _repo.SyncAsync([_work.Path]);
        _repo.FindProject("Work").Should().BeNull();
    }
}
