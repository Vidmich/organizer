using Organizer.Core.Markdown;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

/// <summary>
/// Hand-edited front matter with a value YAML cannot read as a plain scalar (a title with ": " in it)
/// is read as the text written there instead of making the whole file unreadable.
/// </summary>
public sealed class UnquotedValueTests : IDisposable
{
    private readonly TempDataFolder _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void A_title_with_a_colon_is_read_as_written()
    {
        var doc = FrontMatterSerializer.Parse("---\nid: 204\ntitle: T01 - The terrain as a function: the design and the field library\ndone: true\n---\n\nBody.\n");

        doc.FrontMatter["title"].Should().Be("T01 - The terrain as a function: the design and the field library");
        doc.FrontMatter["id"].Should().Be(204, "the other keys are read as usual");
        doc.FrontMatter["done"].Should().Be(true);
        doc.Body.Should().Be("Body.\n");
        doc.QuotedLines.Should().Equal(3);
    }

    [Fact]
    public void Quotes_backslashes_and_a_hash_in_the_value_are_kept()
    {
        var doc = FrontMatterSerializer.Parse("---\ntitle: Fix: \"save\" in C:\\temp, see #12  \n---\n");

        doc.FrontMatter["title"].Should().Be("Fix: \"save\" in C:\\temp, see #12", "trailing blanks are dropped as YAML would");
    }

    [Fact]
    public void Several_broken_lines_are_all_read()
    {
        var doc = FrontMatterSerializer.Parse("---\ntitle: A: b\nid: 3\nsummary: c: d: e\n---\n");

        doc.FrontMatter["title"].Should().Be("A: b");
        doc.FrontMatter["summary"].Should().Be("c: d: e");
        doc.QuotedLines.Should().Equal(2, 4);
    }

    [Fact]
    public void Writing_it_back_quotes_the_value_and_the_file_is_then_valid()
    {
        var doc = FrontMatterSerializer.Parse("---\ntitle: Release: the last steps\n---\n");

        string written = FrontMatterSerializer.Write(doc);

        written.Should().Contain("title: \"Release: the last steps\"\n");
        FrontMatterSerializer.Parse(written).QuotedLines.Should().BeEmpty();
    }

    [Fact]
    public void A_valid_file_reports_no_quoted_lines()
    {
        FrontMatterSerializer.Parse("---\ntitle: \"Release: the last steps\"\nid: 1\n---\n").QuotedLines.Should().BeEmpty();
    }

    [Theory]
    [InlineData("---\nid: 1\ntitle: [unclosed\n---\n")] // a flow list is not taken for text
    [InlineData("---\ntitle: \"unclosed\n---\n")] // nor a quoted value
    [InlineData("---\nmeta:\n  source: a: b\n---\n")] // nor a nested (indented) value
    public void Other_broken_yaml_still_fails_with_the_original_error(string text)
    {
        var act = () => FrontMatterSerializer.Parse(text);

        act.Should().Throw<FrontMatterSerializer.FrontMatterFormatException>();
    }

    [Fact]
    public async Task The_store_loads_such_an_item_warns_once_and_saves_it_quoted()
    {
        _tmp.WriteProject("P");
        _tmp.WriteFile("P/Tasks/_list.md", "---\ntype: tasks\nnextId: 2\n---\n");
        _tmp.WriteFile("P/Tasks/0001-terrain.md", "---\nid: 1\ntitle: T01 - Terrain: the design\ndone: false\n---\n\nBody.\n");
        var logger = new CapturingLogger<FileOrganizerStore>();
        FileOrganizerStore store = _tmp.NewStore(logger: logger);

        var projects = await store.LoadAllAsync();

        TaskItem task = projects.Single(p => p.Name == "P").Lists.Single().Items.Cast<TaskItem>().Single();
        task.Title.Should().Be("T01 - Terrain: the design");
        logger.Errors.Should().BeEmpty("the file is not skipped");
        logger.Warnings.Should().ContainSingle(w => w.Contains("0001-terrain.md") && w.Contains('3'));

        await store.SaveItemAsync(task);

        File.ReadAllText(task.FilePath).Should().Contain("title: \"T01 - Terrain: the design\"", "(the save also renames the file after its title)");
    }
}
