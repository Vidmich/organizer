using Microsoft.Extensions.Logging.Abstractions;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public sealed class ProjectIndexTests : IDisposable
{
    private readonly TempDataFolder _tmp = new();

    public ProjectIndexTests()
    {
        _tmp.WriteFile("Alpha/_project.md", "---\ncreated: 2026-01-01T00:00:00+00:00\n---\n\nAlpha project.\n");
        _tmp.WriteFile("Alpha/Issues/_list.md", "---\ntype: issues\nnextId: 5\norder: 1\ncreated: 2026-01-01T00:00:00+00:00\n---\n\nThe issues.\n");
        _tmp.WriteFile("Alpha/Issues/0001-first.md", "---\nid: 1\ntitle: First\nstatus: in-progress\npriority: high\nlabels: [bug, ui]\ntags: [t1]\norder: 1\ncreated: 2026-01-02T10:00:00+02:00\nupdated: 2026-01-03T11:30:00+02:00\n---\n\nBody of **first**.\n");
        _tmp.WriteFile("Alpha/Tasks/_list.md", "---\ntype: tasks\nnextId: 3\norder: 2\n---\n");
        _tmp.WriteFile("Alpha/Tasks/0001-release.md", "---\nid: 1\ntitle: Release\ndone: false\nmilestone: true\norder: 0\n---\n");
        _tmp.WriteFile("Alpha/Tasks/0002-ship.md", "---\nid: 2\ntitle: Ship\ndone: true\ndue: 2026-09-10\npriority: low\nparent: 1\norder: 1\n---\r\n\r\n- [x] sign\r\n");
        _tmp.WriteFile("Alpha/Notes/_list.md", "---\ntype: notes\nnextId: 2\n---\n");
        _tmp.WriteFile("Alpha/Notes/Ideas/_folder.md", "---\ncreated: 2026-02-01T00:00:00+00:00\n---\n\nIdeas folder.\n");
        _tmp.WriteFile("Alpha/Notes/Ideas/0001-idea.md", "---\nid: 1\ntitle: Idea\ntags: [x, y]\n---\n\nAn idea.\n");
    }

    public void Dispose() => _tmp.Dispose();

    private string IndexPath => _tmp.Sub("Alpha", ProjectIndex.FileName);

    [Fact]
    public async Task Load_writes_the_index_and_a_second_load_comes_from_it()
    {
        var first = await _tmp.NewStore().LoadAllAsync();
        File.Exists(IndexPath).Should().BeTrue();
        string written = _tmp.ReadFile($"Alpha/{ProjectIndex.FileName}");
        written.Should().Contain("\"path\":\"Issues/0001-first.md\"").And.Contain("\"path\":\"Notes/Ideas/_folder.md\"").And.Contain("\"path\":\"_project.md\"");

        // Change the files behind the index's back, keeping their times and lengths: the index still stands in for them.
        Retitle("Alpha/Issues/0001-first.md", "First", "Firxt");
        Retitle("Alpha/Tasks/_list.md", "nextId: 3", "nextId: 9");
        var second = await _tmp.NewStore().LoadAllAsync();

        _tmp.ReadFile($"Alpha/{ProjectIndex.FileName}").Should().Be(written, "nothing differed, so the index was not rewritten");
        Project alpha = second.Single(p => p.Name == "Alpha");
        alpha.Lists.Single(l => l.Name == "Issues").Items.Single().Title.Should().Be("First");
        alpha.Lists.Single(l => l.Name == "Tasks").NextId.Should().Be(3);
        Same(first.Single(p => p.Name == "Alpha"), alpha);
    }

    [Fact]
    public async Task Changed_files_are_read_again_and_the_index_rewritten()
    {
        await _tmp.NewStore().LoadAllAsync();
        string before = _tmp.ReadFile($"Alpha/{ProjectIndex.FileName}");

        _tmp.WriteFile("Alpha/Issues/0001-first.md", "---\nid: 1\ntitle: Renamed\nstatus: closed\n---\n\nNew body.\n");
        File.SetLastWriteTimeUtc(_tmp.Sub("Alpha", "Issues", "0001-first.md"), DateTime.UtcNow.AddMinutes(1));
        _tmp.WriteFile("Alpha/Issues/0002-second.md", "---\nid: 2\ntitle: Second\n---\n");
        File.Delete(_tmp.Sub("Alpha", "Tasks", "0002-ship.md"));
        _tmp.WriteFile("Alpha/Tasks/_list.md", "---\ntype: tasks\nnextId: 7\norder: 2\n---\n\nChanged.\n");
        File.SetLastWriteTimeUtc(_tmp.Sub("Alpha", "Tasks", "_list.md"), DateTime.UtcNow.AddMinutes(1));

        var projects = await _tmp.NewStore().LoadAllAsync();

        Project alpha = projects.Single(p => p.Name == "Alpha");
        var issues = alpha.Lists.Single(l => l.Name == "Issues").Items.Cast<Issue>().OrderBy(i => i.Id).ToList();
        issues.Select(i => i.Title).Should().Equal("Renamed", "Second");
        issues[0].Status.Should().Be(IssueStatus.Closed);
        issues[0].Body.Should().Be("New body.\n");
        ItemList tasks = alpha.Lists.Single(l => l.Name == "Tasks");
        tasks.Items.Should().ContainSingle().Which.Title.Should().Be("Release");
        tasks.NextId.Should().Be(7);

        string after = _tmp.ReadFile($"Alpha/{ProjectIndex.FileName}");
        after.Should().NotBe(before);
        after.Should().Contain("\"path\":\"Issues/0002-second.md\"").And.NotContain("Tasks/0002-ship.md").And.Contain("\"title\":\"Renamed\"");
    }

    [Fact]
    public async Task Items_with_extra_fields_are_never_indexed()
    {
        _tmp.WriteFile("Alpha/Issues/0003-extra.md", "---\nid: 3\ntitle: Extra\ncustom: 42\n---\n");

        var first = await _tmp.NewStore().LoadAllAsync();
        Issue extra = first.Single(p => p.Name == "Alpha").Lists.Single(l => l.Name == "Issues").Items.Cast<Issue>().Single(i => i.Id == 3);
        extra.ExtraFields.Should().ContainKey("custom");
        _tmp.ReadFile($"Alpha/{ProjectIndex.FileName}").Should().NotContain("0003-extra.md");

        var second = await _tmp.NewStore().LoadAllAsync();
        Issue again = second.Single(p => p.Name == "Alpha").Lists.Single(l => l.Name == "Issues").Items.Cast<Issue>().Single(i => i.Id == 3);
        again.ExtraFields.Should().ContainKey("custom");
    }

    [Fact]
    public async Task A_corrupt_or_outdated_index_is_ignored_and_replaced()
    {
        var expected = await _tmp.NewStore().LoadAllAsync();

        File.WriteAllText(IndexPath, "{ not json");
        var fromCorrupt = await _tmp.NewStore().LoadAllAsync();
        Same(expected.Single(p => p.Name == "Alpha"), fromCorrupt.Single(p => p.Name == "Alpha"));
        _tmp.ReadFile($"Alpha/{ProjectIndex.FileName}").Should().StartWith("{\"version\":1,");

        File.WriteAllText(IndexPath, "{\"version\":999,\"items\":[],\"metadata\":[]}");
        var fromOutdated = await _tmp.NewStore().LoadAllAsync();
        Same(expected.Single(p => p.Name == "Alpha"), fromOutdated.Single(p => p.Name == "Alpha"));
        _tmp.ReadFile($"Alpha/{ProjectIndex.FileName}").Should().StartWith("{\"version\":1,");
    }

    [Fact]
    public async Task Entries_round_trip_every_field()
    {
        var index = ProjectIndex.Load(_tmp.Sub("Alpha"), NullLogger.Instance);
        var file = new FileInfo(_tmp.Sub("Alpha", "Tasks", "0002-ship.md"));
        var task = new TaskItem
        {
            Id = 2,
            Title = "Ship",
            Body = "- [x] sign\r\n",
            LineEnding = "\r\n",
            Order = 1,
            Tags = ["a", "b"],
            Created = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.FromHours(2)),
            Updated = new DateTimeOffset(2026, 1, 3, 11, 30, 0, TimeSpan.FromHours(-7)),
            Done = true,
            Due = new DateOnly(2026, 9, 10),
            Priority = Priority.Low,
            ParentId = 1,
            IsMilestone = false,
        };
        index.Record(file, task);
        index.Changed.Should().BeTrue();
        await index.SaveAsync();

        var reloaded = ProjectIndex.Load(_tmp.Sub("Alpha"), NullLogger.Instance);
        reloaded.Count.Should().Be(1);
        reloaded.TryGet(file, ListType.Issues).Should().BeNull("the entry is a task");
        var back = reloaded.TryGet(file, ListType.Tasks).Should().BeOfType<TaskItem>().Subject;
        back.Should().BeEquivalentTo(task, o => o.Excluding(t => t.FilePath).Excluding(t => t.List).Excluding(t => t.Folder));
        back.Created.Offset.Should().Be(TimeSpan.FromHours(2));
        back.Updated.Offset.Should().Be(TimeSpan.FromHours(-7));

        File.SetLastWriteTimeUtc(file.FullName, DateTime.UtcNow.AddMinutes(5));
        reloaded.TryGet(new FileInfo(file.FullName), ListType.Tasks).Should().BeNull("the file changed");
    }

    [Fact]
    public void Index_file_is_ignored_by_the_path_classifier()
    {
        DataPath.Classify(_tmp.Path, IndexPath).Kind.Should().Be(DataPathKind.Ignored);
    }

    /// <summary>Edits a file in place without changing its length or last-write time.</summary>
    private void Retitle(string relative, string from, string to)
    {
        string path = System.IO.Path.Combine(_tmp.Path, relative);
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, File.ReadAllText(path).Replace(from, to));
        File.SetLastWriteTimeUtc(path, stamp);
    }

    private static void Same(Project expected, Project actual)
    {
        actual.Description.Should().Be(expected.Description);
        actual.Created.Should().Be(expected.Created);
        actual.Lists.Select(l => l.Name).Should().Equal(expected.Lists.Select(l => l.Name));
        foreach ((ItemList e, ItemList a) in expected.Lists.Zip(actual.Lists))
        {
            a.Type.Should().Be(e.Type);
            a.NextId.Should().Be(e.NextId);
            a.Order.Should().Be(e.Order);
            a.Created.Should().Be(e.Created);
            a.AllFolders().Select(f => (f.RelativePath, f.Description, f.Created)).Should().Equal(e.AllFolders().Select(f => (f.RelativePath, f.Description, f.Created)));
            a.Items.Should().BeEquivalentTo(e.Items, o => o
                .Excluding(i => i.List).Excluding(i => i.Folder)
                .RespectingRuntimeTypes()
                .WithStrictOrdering());
            a.Items.Select(i => i.Folder?.RelativePath).Should().Equal(e.Items.Select(i => i.Folder?.RelativePath));
        }
    }
}
