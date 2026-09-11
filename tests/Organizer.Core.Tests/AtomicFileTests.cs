using System.Text;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public sealed class AtomicFileTests : IDisposable
{
    private readonly TempDataFolder _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public async Task Write_creates_the_file_as_utf8_without_bom_and_leaves_no_temp_file()
    {
        string path = _tmp.Sub("note.md");

        await AtomicFile.WriteAllTextAsync(path, "---\ntitle: Ünïcödé\n---\n");

        byte[] bytes = await File.ReadAllBytesAsync(path);
        bytes.Should().StartWith("---"u8.ToArray(), "no BOM is written");
        Encoding.UTF8.GetString(bytes).Should().Be("---\ntitle: Ünïcödé\n---\n");
        Directory.EnumerateFiles(_tmp.Path).Should().ContainSingle().Which.Should().Be(path);
    }

    [Fact]
    public async Task Write_replaces_existing_content_and_leaves_no_temp_file()
    {
        string path = _tmp.Sub("note.md");
        await File.WriteAllTextAsync(path, "old, and much longer than the replacement\n");

        await AtomicFile.WriteAllTextAsync(path, "new\n");

        (await File.ReadAllTextAsync(path)).Should().Be("new\n");
        Directory.EnumerateFiles(_tmp.Path, "*" + AtomicFile.TempExtension).Should().BeEmpty();
    }

    [Fact]
    public async Task Failed_write_keeps_the_old_content_and_removes_the_temp_file()
    {
        string path = _tmp.Sub("note.md");
        await File.WriteAllTextAsync(path, "old\n");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) // the target cannot be replaced while open exclusively
        {
            var act = () => AtomicFile.WriteAllTextAsync(path, "new\n");

            (await act.Should().ThrowAsync<Exception>()).Which.Should().Match(e => e is IOException || e is UnauthorizedAccessException);
        }

        (await File.ReadAllTextAsync(path)).Should().Be("old\n");
        Directory.EnumerateFiles(_tmp.Path).Should().ContainSingle().Which.Should().Be(path);
    }

    [Fact]
    public async Task Cancelled_write_leaves_nothing_behind()
    {
        string path = _tmp.Sub("note.md");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => AtomicFile.WriteAllTextAsync(path, new string('x', 1 << 20), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        Directory.EnumerateFiles(_tmp.Path).Should().BeEmpty();
    }
}
