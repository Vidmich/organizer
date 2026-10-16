using Organizer.Core.Model;

namespace Organizer.Core.Tests;

/// <summary>Item files without <c>created</c> / <c>updated</c> take the file system's times instead of year 1.</summary>
public sealed class MissingTimesTests : IDisposable
{
    private static readonly DateTime CreatedOnDisk = new(2026, 3, 4, 10, 0, 0, DateTimeKind.Local);
    private static readonly DateTime WrittenOnDisk = new(2026, 5, 6, 12, 30, 0, DateTimeKind.Local);

    private readonly TempDataFolder _tmp = new();

    public MissingTimesTests()
    {
        _tmp.WriteProject("P");
        _tmp.WriteFile("P/Issues/_list.md", "---\ntype: issues\nnextId: 5\n---\n");
        Write("0001-no-times.md", "---\nid: 1\ntitle: No times\n---\n");
        Write("0002-created-only.md", "---\nid: 2\ntitle: Created only\ncreated: 2026-01-02T03:04:05+01:00\n---\n");
        Write("0003-both.md", "---\nid: 3\ntitle: Both\ncreated: 2026-01-02T03:04:05+01:00\nupdated: 2026-01-09T03:04:05+01:00\n---\n");
        Write("0004-bad-created.md", "---\nid: 4\ntitle: Bad\ncreated: someday\n---\n");
    }

    public void Dispose() => _tmp.Dispose();

    private void Write(string name, string text)
    {
        _tmp.WriteFile("P/Issues/" + name, text);
        string path = _tmp.Sub("P", "Issues", name);
        File.SetCreationTime(path, CreatedOnDisk);
        File.SetLastWriteTime(path, WrittenOnDisk);
    }

    private async Task<Dictionary<int, Item>> Load()
    {
        var projects = await _tmp.NewStore().LoadAllAsync();
        return projects.Single(p => p.Name == "P").Lists.Single().Items.ToDictionary(i => i.Id);
    }

    [Fact]
    public async Task Missing_times_come_from_the_file()
    {
        Item item = (await Load())[1];

        item.Created.Should().Be(new DateTimeOffset(CreatedOnDisk));
        item.Updated.Should().Be(new DateTimeOffset(WrittenOnDisk));
    }

    [Fact]
    public async Task A_missing_updated_is_the_last_write()
    {
        Item item = (await Load())[2];

        item.Created.Should().Be(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1)), "written in the file");
        item.Updated.Should().Be(new DateTimeOffset(WrittenOnDisk));
    }

    [Fact]
    public async Task Times_in_the_file_win()
    {
        Item item = (await Load())[3];

        item.Created.Should().Be(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1)));
        item.Updated.Should().Be(new DateTimeOffset(2026, 1, 9, 3, 4, 5, TimeSpan.FromHours(1)));
    }

    [Fact]
    public async Task An_unreadable_created_also_falls_back()
    {
        (await Load())[4].Created.Should().Be(new DateTimeOffset(CreatedOnDisk));
    }

    [Fact]
    public async Task A_file_copied_in_later_is_created_no_later_than_it_was_written()
    {
        string path = _tmp.Sub("P", "Issues", "0001-no-times.md");
        File.SetCreationTime(path, WrittenOnDisk.AddDays(30)); // copying resets the creation time, not the write time

        (await Load())[1].Created.Should().Be(new DateTimeOffset(WrittenOnDisk));
    }

    [Fact]
    public async Task The_fallback_survives_the_index_and_the_file_is_not_rewritten()
    {
        string path = _tmp.Sub("P", "Issues", "0001-no-times.md");
        string before = File.ReadAllText(path);
        await Load(); // writes the index

        Item item = (await Load())[1];

        item.Created.Should().Be(new DateTimeOffset(CreatedOnDisk));
        File.ReadAllText(path).Should().Be(before);
    }
}
