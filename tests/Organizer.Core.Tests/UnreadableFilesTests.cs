using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

/// <summary>Item files that cannot be read are left out, listed in <see cref="IOrganizerStore.UnreadableFiles"/> and never cost an id.</summary>
public sealed class UnreadableFilesTests : IDisposable
{
    private const string Broken = "---\nid: 9\ntitle: \"never closed\nstatus: open\n---\n";

    private readonly TempDataFolder _tmp = new();

    public UnreadableFilesTests()
    {
        _tmp.WriteProject("Work");
        _tmp.WriteFile("Work/Issues/_list.md", "---\ntype: issues\nnextId: 2\n---\n");
        // With its times written down (as the app writes them), restoring the same text is no change to the item.
        _tmp.WriteFile("Work/Issues/0001-fine.md", "---\nid: 1\ntitle: Fine\nstatus: open\ncreated: 2026-01-01T00:00:00+00:00\nupdated: 2026-01-01T00:00:00+00:00\n---\n");
        _tmp.WriteFile("Work/Issues/0009-broken.md", Broken);
    }

    public void Dispose() => _tmp.Dispose();

    private string BrokenPath => _tmp.Sub("Work", "Issues", "0009-broken.md");

    [Fact]
    public async Task A_broken_file_is_left_out_and_listed_with_its_reason()
    {
        FileOrganizerStore store = _tmp.NewStore();

        var projects = await store.LoadAllAsync();

        projects.Single(p => p.Name == "Work").Lists.Single().Items.Select(i => i.Title).Should().Equal("Fine");
        UnreadableFile file = store.UnreadableFiles.Should().ContainSingle().Subject;
        file.Path.Should().Be(BrokenPath);
        file.Reason.Should().Contain("line");
    }

    [Fact]
    public async Task It_stays_listed_on_the_next_start_although_the_index_is_used()
    {
        await _tmp.NewStore().LoadAllAsync(); // writes the index; the broken file is not in it

        FileOrganizerStore second = _tmp.NewStore();
        await second.LoadAllAsync();

        second.UnreadableFiles.Select(f => f.Path).Should().Equal(BrokenPath);
    }

    [Fact]
    public async Task A_fixed_or_deleted_file_drops_out_of_the_list()
    {
        FileOrganizerStore store = _tmp.NewStore();
        var projects = await store.LoadAllAsync();
        ItemList issues = projects.Single(p => p.Name == "Work").Lists.Single();

        _tmp.WriteFile("Work/Issues/0009-broken.md", "---\nid: 9\ntitle: Fixed\nstatus: open\n---\n");
        (await store.ReloadItemAsync(issues, BrokenPath)).Kind.Should().Be(ItemReloadKind.Added);
        store.UnreadableFiles.Should().BeEmpty();

        _tmp.WriteFile("Work/Issues/0009-broken.md", Broken);
        (await store.ReloadItemAsync(issues, BrokenPath)).Kind.Should().Be(ItemReloadKind.Unreadable);
        store.UnreadableFiles.Should().ContainSingle();

        File.Delete(BrokenPath);
        store.UnreadableFiles.Should().BeEmpty("a file that is gone is not reported");
    }

    [Fact]
    public async Task A_new_item_never_takes_the_id_of_an_unreadable_file()
    {
        var repo = new OrganizerRepository(_tmp.NewStore());
        await repo.LoadAsync();
        ItemList issues = repo.Projects.Single(p => p.Name == "Work").Lists.Single();

        Item created = await repo.CreateItemAsync(issues, new Issue { Title = "New" });

        created.Id.Should().Be(10, "0009-broken.md holds id 9 even though it could not be read");
    }

    [Fact]
    public async Task A_file_that_breaks_on_disk_raises_UnreadableFilesChanged_and_keeps_the_item()
    {
        var repo = new OrganizerRepository(_tmp.NewStore());
        await repo.LoadAsync();
        ItemList issues = repo.Projects.Single(p => p.Name == "Work").Lists.Single();
        Item fine = issues.Items.Single();
        var events = new List<RepositoryChangedEventArgs>();
        repo.Changed += (_, e) => events.Add(e);

        string path = _tmp.Sub("Work", "Issues", "0001-fine.md");
        _tmp.WriteFile("Work/Issues/0001-fine.md", "---\nid: 1\ntitle: [half typed\n---\n");
        await repo.SyncAsync([path]);

        RepositoryChangedEventArgs e = events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.UnreadableFilesChanged);
        e.Item.Should().BeSameAs(fine);
        issues.Items.Should().ContainSingle().Which.Title.Should().Be("Fine", "the last good state is kept");
        repo.Store.UnreadableFiles.Select(f => f.Path).Should().Contain(path);
    }

    [Fact]
    public async Task A_broken_file_fixed_back_to_what_its_item_holds_still_raises_UnreadableFilesChanged()
    {
        var repo = new OrganizerRepository(_tmp.NewStore());
        await repo.LoadAsync();
        string path = _tmp.Sub("Work", "Issues", "0001-fine.md");
        string good = File.ReadAllText(path);
        File.WriteAllText(path, "---\nid: 1\ntitle: [half typed\n---\n");
        await repo.SyncAsync([path]);
        var events = new List<RepositoryChangedEventArgs>();
        repo.Changed += (_, e) => events.Add(e);

        File.WriteAllText(path, good);
        await repo.SyncAsync([path]);

        events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.UnreadableFilesChanged, "nothing else changed, but the warning must go");
        repo.Store.UnreadableFiles.Select(f => f.Path).Should().NotContain(path);
    }
}
