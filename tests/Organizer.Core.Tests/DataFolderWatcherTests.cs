using Microsoft.Extensions.Time.Testing;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

/// <summary>Event filtering and debouncing, driven through <see cref="DataFolderWatcher.OnFileSystemEvent"/> with a fake clock.</summary>
public sealed class DataFolderWatcherTests : IAsyncLifetime
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);
    private readonly TempDataFolder _tmp = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 9, 11, 10, 0, 0, TimeSpan.Zero));
    private readonly OrganizerRepository _repo;
    private readonly DataFolderWatcher _watcher;
    private readonly List<RepositoryChangedEventArgs> _events = [];
    private ItemList _notes = null!;

    public DataFolderWatcherTests()
    {
        // The store's clock drives SelfWriteTracker; the same fake clock drives the debouncer.
        _repo = new OrganizerRepository(_tmp.NewStore(_time));
        _watcher = new DataFolderWatcher(_repo, Debounce, _time);
    }

    public async Task InitializeAsync()
    {
        await _repo.LoadAsync();
        _notes = _repo.FindList(_repo.DefaultProject!, "Notes")!;
        _repo.Changed += (_, e) => _events.Add(e);
    }

    public Task DisposeAsync()
    {
        _watcher.Dispose();
        _tmp.Dispose();
        return Task.CompletedTask;
    }

    private string ItemPath(string name) => _tmp.Sub(Project.DefaultName, "Notes", name);

    private void WriteExternal(string name, string title) =>
        File.WriteAllText(ItemPath(name), $"---\nid: {name[..4]}\ntitle: {title}\n---\n");

    [Fact]
    public async Task External_change_is_applied_after_the_debounce_period()
    {
        WriteExternal("0001-hello.md", "Hello");
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Created, ItemPath("0001-hello.md"));
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, ItemPath("0001-hello.md"));
        _watcher.IsBusy.Should().BeTrue();

        _time.Advance(Debounce - TimeSpan.FromMilliseconds(1));
        _events.Should().BeEmpty();

        _time.Advance(TimeSpan.FromMilliseconds(1));
        await _watcher.FlushAsync();

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.ItemAdded);
        _notes.Items.Should().ContainSingle().Which.Title.Should().Be("Hello");
        _watcher.IsBusy.Should().BeFalse();
    }

    [Fact]
    public async Task Own_writes_are_suppressed()
    {
        var item = await _repo.CreateItemAsync(_notes, new Note { Title = "Mine" });
        _events.Clear();

        // What FileSystemWatcher reports for an atomic write: temp file events, then the rename onto the target.
        string tmp = item.FilePath + ".1234.tmp";
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Created, tmp);
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, tmp);
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Renamed, item.FilePath, tmp);
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, _notes.Path);
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, Path.Combine(_notes.Path, ItemList.MetadataFileName));

        _watcher.IsBusy.Should().BeFalse("nothing external was queued");
        _time.Advance(Debounce * 2);
        await _watcher.FlushAsync();
        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task Own_write_followed_by_a_later_external_edit_is_seen()
    {
        var item = await _repo.CreateItemAsync(_notes, new Note { Title = "Mine" });
        _events.Clear();

        _time.Advance(SelfWriteTracker.DefaultWindow + TimeSpan.FromSeconds(1));
        File.WriteAllText(item.FilePath, File.ReadAllText(item.FilePath).Replace("Mine", "Theirs"));
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, item.FilePath);
        _time.Advance(Debounce);
        await _watcher.FlushAsync();

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.ItemChanged);
        e.IsExternal.Should().BeTrue();
        e.PreviousItem.Should().BeSameAs(item);
        e.Item!.Title.Should().Be("Theirs");
    }

    [Fact]
    public async Task Own_folder_operations_are_suppressed()
    {
        var project = await _repo.CreateProjectAsync("Mine");
        var list = await _repo.CreateListAsync(project, "Tasks", ListType.Tasks);
        await _repo.RenameProjectAsync(project, "Ours");
        _events.Clear();

        _watcher.OnFileSystemEvent(WatcherChangeTypes.Created, _tmp.Sub("Mine"));
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Created, _tmp.Sub("Mine", "Tasks"));
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Renamed, _tmp.Sub("Ours"), _tmp.Sub("Mine"));
        list.Path.Should().Be(_tmp.Sub("Ours", "Tasks"));

        _watcher.IsBusy.Should().BeFalse();
    }

    [Fact]
    public async Task Temp_files_dot_folders_and_directory_timestamps_are_ignored()
    {
        Directory.CreateDirectory(_tmp.Sub(".git"));
        _tmp.WriteFile(".git/index", "x");
        _tmp.WriteFile("No project/Notes/0001-x.md.abcd.tmp", "x");

        _watcher.OnFileSystemEvent(WatcherChangeTypes.Created, _tmp.Sub(".git"));
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, _tmp.Sub(".git", "index"));
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Created, ItemPath("0001-x.md.abcd.tmp"));
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, _notes.Path);
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, _tmp.Path);
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, _tmp.Sub("elsewhere", "0001-x.md"));

        _watcher.IsBusy.Should().BeFalse();
        await _watcher.FlushAsync();
        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task Burst_of_events_for_one_file_yields_one_change()
    {
        var item = await _repo.CreateItemAsync(_notes, new Note { Title = "Mine" });
        _events.Clear();
        _time.Advance(SelfWriteTracker.DefaultWindow + TimeSpan.FromSeconds(1));
        File.WriteAllText(item.FilePath, File.ReadAllText(item.FilePath).Replace("Mine", "Edited"));

        for (int i = 0; i < 5; i++)
        {
            _watcher.OnFileSystemEvent(WatcherChangeTypes.Changed, item.FilePath);
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }

        _events.Should().BeEmpty("the quiet period keeps being extended");
        _time.Advance(Debounce);
        await _watcher.FlushAsync();

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.ItemChanged);
    }

    [Fact]
    public async Task Rename_queues_both_paths()
    {
        var item = await _repo.CreateItemAsync(_notes, new Note { Title = "Mine" });
        _events.Clear();
        _time.Advance(SelfWriteTracker.DefaultWindow + TimeSpan.FromSeconds(1));
        string renamed = ItemPath("0001-renamed.md");
        File.Move(item.FilePath, renamed);

        _watcher.OnFileSystemEvent(WatcherChangeTypes.Renamed, renamed, item.FilePath);
        _time.Advance(Debounce);
        await _watcher.FlushAsync();

        var e = _events.Should().ContainSingle().Subject;
        e.Kind.Should().Be(ChangeKind.ItemChanged);
        e.Item!.FilePath.Should().Be(renamed);
        _notes.Items.Should().ContainSingle();
    }

    [Fact]
    public async Task Deleted_file_removes_the_item()
    {
        var item = await _repo.CreateItemAsync(_notes, new Note { Title = "Mine" });
        _events.Clear();
        _time.Advance(SelfWriteTracker.DefaultWindow + TimeSpan.FromSeconds(1));
        File.Delete(item.FilePath);

        _watcher.OnFileSystemEvent(WatcherChangeTypes.Deleted, item.FilePath);
        _time.Advance(Debounce);
        await _watcher.FlushAsync();

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.ItemRemoved);
        _notes.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_reloads_everything()
    {
        WriteExternal("0005-unseen.md", "Unseen");
        WriteExternal("0006-pending.md", "Pending");
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Created, ItemPath("0006-pending.md"));

        await _watcher.RefreshAsync();

        _events.Should().ContainSingle().Which.Kind.Should().Be(ChangeKind.Reset);
        _repo.FindList(_repo.DefaultProject!, "Notes")!.Items.Select(i => i.Id).Should().Equal(5, 6);
        _watcher.IsBusy.Should().BeFalse();
    }

    [Fact]
    public async Task Throwing_subscriber_is_not_a_sync_failure()
    {
        var failures = new List<Exception>();
        _watcher.SyncFailed += (_, ex) => failures.Add(ex);
        _repo.Changed += (_, _) => throw new InvalidOperationException("subscriber");

        WriteExternal("0001-a.md", "A");
        _watcher.OnFileSystemEvent(WatcherChangeTypes.Created, ItemPath("0001-a.md"));
        await _watcher.FlushAsync();

        failures.Should().BeEmpty("a throwing subscriber is the repository's problem, not a sync failure");
        _notes.Items.Should().ContainSingle();
        _watcher.IsBusy.Should().BeFalse();
    }

    [Fact]
    public void Start_and_stop_are_idempotent_and_dispose_is_final()
    {
        _watcher.IsRunning.Should().BeFalse();
        _watcher.Start();
        _watcher.Start();
        _watcher.IsRunning.Should().BeTrue();
        _watcher.RootPath.Should().Be(_tmp.Path);

        _watcher.Stop();
        _watcher.Stop();
        _watcher.IsRunning.Should().BeFalse();

        _watcher.Dispose();
        _watcher.Dispose();
        var act = () => _watcher.Start();
        act.Should().Throw<ObjectDisposedException>();
    }
}

/// <summary>End-to-end through a real <see cref="FileSystemWatcher"/>.</summary>
[Trait("Category", "Integration")]
public sealed class DataFolderWatcherIntegrationTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private readonly TempDataFolder _tmp = new();
    private readonly OrganizerRepository _repo;
    private readonly DataFolderWatcher _watcher;
    private readonly List<RepositoryChangedEventArgs> _events = [];
    private ItemList _notes = null!;

    public DataFolderWatcherIntegrationTests()
    {
        _repo = new OrganizerRepository(_tmp.NewStore());
        _watcher = new DataFolderWatcher(_repo);
    }

    public async Task InitializeAsync()
    {
        await _repo.LoadAsync();
        _notes = _repo.FindList(_repo.DefaultProject!, "Notes")!;
        _repo.Changed += (_, e) =>
        {
            lock (_events)
            {
                _events.Add(e);
            }
        };
        _watcher.Start();
    }

    public Task DisposeAsync()
    {
        _watcher.Dispose();
        _tmp.Dispose();
        return Task.CompletedTask;
    }

    private Task<RepositoryChangedEventArgs> WaitForAsync(ChangeKind kind) => WaitForAsync(e => e.Kind == kind);

    private async Task<RepositoryChangedEventArgs> WaitForAsync(Func<RepositoryChangedEventArgs, bool> match)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            lock (_events)
            {
                var hit = _events.FirstOrDefault(match);
                if (hit is not null)
                {
                    return hit;
                }
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"No matching repository event within {Timeout}. Got: {string.Join(", ", _events)}");
    }

    [Fact]
    public async Task Editing_a_file_externally_updates_the_item()
    {
        string path = _tmp.Sub(Project.DefaultName, "Notes", "0001-hello.md");
        File.WriteAllText(path, "---\nid: 1\ntitle: Hello\n---\n");
        var added = await WaitForAsync(ChangeKind.ItemAdded);
        added.IsExternal.Should().BeTrue();
        added.Item!.Title.Should().Be("Hello");

        File.WriteAllText(path, "---\nid: 1\ntitle: Hello again\n---\n");
        var changed = await WaitForAsync(ChangeKind.ItemChanged);
        changed.Item!.Title.Should().Be("Hello again");
        changed.PreviousItem.Should().BeSameAs(added.Item);

        File.Delete(path);
        await WaitForAsync(ChangeKind.ItemRemoved);
        _notes.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Creating_a_folder_in_explorer_adds_no_project()
    {
        Directory.CreateDirectory(_tmp.Sub("NewProj"));
        _tmp.WriteFile("NewProj/_project.md", "---\ncreated: 2026-01-01T00:00:00+00:00\n---\n");

        await Task.Delay(_watcher.Debounce * 3);
        await _watcher.FlushAsync();

        _events.Should().BeEmpty("a folder that is not in the list of projects is ignored");
        _repo.FindProject("NewProj").Should().BeNull();
    }

    [Fact]
    public async Task Own_saves_do_not_come_back_as_external_changes()
    {
        var item = await _repo.CreateItemAsync(_notes, new Note { Title = "Mine" });
        item.Body = "edited\n";
        await _repo.SaveItemAsync(item);
        item.Title = "Mine renamed";
        await _repo.SaveItemAsync(item);
        var project = await _repo.CreateProjectAsync("Own");
        await _repo.RenameProjectAsync(project, "Owned");
        await _repo.DeleteItemAsync(item);

        await Task.Delay(_watcher.Debounce * 3);
        await _watcher.FlushAsync();

        _events.Where(e => e.IsExternal).Should().BeEmpty();
        _watcher.IsBusy.Should().BeFalse();
    }
}
