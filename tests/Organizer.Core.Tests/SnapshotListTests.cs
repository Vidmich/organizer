using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public sealed class SnapshotListTests : IDisposable
{
    private readonly TempDataFolder _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Behaves_like_a_list()
    {
        var list = new SnapshotList<string> { "a", "c" };

        list.Insert(1, "b");
        list.Add("d");
        list.Should().Equal("a", "b", "c", "d");
        list.IndexOf("c").Should().Be(2);
        list.Contains("x").Should().BeFalse();

        list[0] = "A";
        list.Remove("c").Should().BeTrue();
        list.Remove("x").Should().BeFalse();
        list.RemoveAt(0);
        list.Should().Equal("b", "d");
        list.Count.Should().Be(2);

        var copy = new string[3];
        list.CopyTo(copy, 1);
        copy.Should().Equal(null, "b", "d");

        list.ReplaceAll(["z", "y"]);
        list.Should().Equal("z", "y");
        list.Clear();
        list.Should().BeEmpty();
    }

    [Fact]
    public void Out_of_range_positions_throw_like_a_list()
    {
        var list = new SnapshotList<int> { 1 };

        list.Invoking(l => l.Insert(2, 9)).Should().Throw<ArgumentOutOfRangeException>();
        list.Invoking(l => l.RemoveAt(1)).Should().Throw<ArgumentOutOfRangeException>();
        list.Invoking(l => l[1]).Should().Throw<IndexOutOfRangeException>();
    }

    [Fact]
    public void An_enumeration_sees_the_list_as_it_was_when_it_started()
    {
        var list = new SnapshotList<int> { 1, 2, 3 };
        var seen = new List<int>();

        foreach (int i in list)
        {
            seen.Add(i);
            list.Add(i * 10); // would throw "collection was modified" on a List<T>
            list.Remove(3);
        }

        seen.Should().Equal(1, 2, 3);
        list.Should().Equal(1, 2, 10, 20, 30);
    }

    [Fact]
    public void ReplaceAll_falls_back_to_clear_and_add_for_other_lists()
    {
        IList<int> plain = new List<int> { 1, 2 };

        plain.ReplaceAll(plain.Reverse().ToList());

        plain.Should().Equal(2, 1);
    }

    [Fact]
    public void The_model_collections_are_snapshot_lists()
    {
        var project = new Project("P", @"C:\P");
        var list = new ItemList(project, "L", ListType.Notes, @"C:\P\L");

        project.Lists.Should().BeOfType<SnapshotList<ItemList>>();
        list.Items.Should().BeOfType<SnapshotList<Item>>();
        list.Folders.Should().BeOfType<SnapshotList<NoteFolder>>();
        new NoteFolder(list, null, "F", @"C:\P\L\F").Folders.Should().BeOfType<SnapshotList<NoteFolder>>();
    }

    [Fact]
    public async Task Reading_while_the_repository_writes_never_fails()
    {
        // What the MCP server and the UI do while a write from another thread lands. With plain lists
        // this failed about once per 2,500 reads with "collection was modified".
        var repo = new OrganizerRepository(_tmp.NewStore());
        await repo.LoadAsync();
        Project project = await repo.CreateProjectAsync("P");
        ItemList issues = await repo.CreateListAsync(project, "Issues", ListType.Issues);
        for (int i = 0; i < 100; i++)
        {
            await repo.CreateItemAsync(issues, new Issue { Title = "seed " + i });
        }

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        int reads = 0;
        Exception? failure = null;
        Task[] readers = Enumerable.Range(0, 3).Select(reader => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested && failure is null)
            {
                try
                {
                    _ = issues.Items.OfType<Issue>().Where(i => i.Status == IssueStatus.Open).OrderBy(i => i.Order).Take(50).ToList();
                    _ = project.Lists.Sum(l => l.Items.Count);
                    Interlocked.Increment(ref reads);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            }
        })).ToArray();

        var created = new List<Item>();
        while (!stop.IsCancellationRequested && failure is null)
        {
            created.Add(await repo.CreateItemAsync(issues, new Issue { Title = "new" }));
            if (created.Count > 10)
            {
                await repo.DeleteItemAsync(created[0]);
                created.RemoveAt(0);
            }
        }

        await Task.WhenAll(readers);
        failure.Should().BeNull();
        reads.Should().BeGreaterThan(1000);
    }
}
