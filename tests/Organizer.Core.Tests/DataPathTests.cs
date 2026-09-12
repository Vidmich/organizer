using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public class DataPathTests
{
    private const string Root = @"C:\data\root";

    [Theory]
    [InlineData(@"C:\data\root\Work", DataPathKind.ProjectFolder, @"C:\data\root\Work", null)]
    [InlineData(@"C:\data\root\Work\_project.md", DataPathKind.ProjectMetadata, @"C:\data\root\Work", null)]
    [InlineData(@"C:\data\root\Work\Issues", DataPathKind.ListFolder, @"C:\data\root\Work", @"C:\data\root\Work\Issues")]
    [InlineData(@"C:\data\root\Work\Issues\_list.md", DataPathKind.ListMetadata, @"C:\data\root\Work", @"C:\data\root\Work\Issues")]
    [InlineData(@"C:\data\root\Work\Issues\0001-crash.md", DataPathKind.ItemFile, @"C:\data\root\Work", @"C:\data\root\Work\Issues")]
    [InlineData(@"C:\data\root\Work\Issues\0001.md", DataPathKind.ItemFile, @"C:\data\root\Work", @"C:\data\root\Work\Issues")]
    [InlineData(@"C:\DATA\ROOT\Work\Issues\0001-crash.MD", DataPathKind.ItemFile, @"C:\data\root\Work", @"C:\data\root\Work\Issues")]
    [InlineData(@"C:\data\root\Work\Issues\_LIST.md", DataPathKind.ListMetadata, @"C:\data\root\Work", @"C:\data\root\Work\Issues")]
    public void Classifies_paths_in_the_model_layout(string path, DataPathKind kind, string? projectPath, string? listPath)
    {
        var info = DataPath.Classify(Root, path);

        info.Kind.Should().Be(kind);
        info.ProjectPath.Should().Be(projectPath);
        info.ListPath.Should().Be(listPath);
    }

    [Theory]
    [InlineData(@"C:\data\root")]
    [InlineData(@"C:\data\other\Work\Issues\0001-x.md")]
    [InlineData(@"C:\data\root\.git")]
    [InlineData(@"C:\data\root\.git\HEAD")]
    [InlineData(@"C:\data\root\Work\.obsidian\x.md")]
    [InlineData(@"C:\data\root\Work\Issues\0001-x.md.a1b2.tmp")]
    [InlineData(@"C:\data\root\Work\Issues\0001-x.md.TMP")]
    [InlineData(@"C:\data\root\readme.md")]
    [InlineData(@"C:\data\root\Work\notes.md")]
    [InlineData(@"C:\data\root\Work\Issues\readme.md")]
    [InlineData(@"C:\data\root\Work\Issues\_other.md")]
    [InlineData(@"C:\data\root\Work\Issues\attachment.png")]
    [InlineData(@"C:\data\root\Work\Notes\Sub\attachment.png")]
    [InlineData(@"C:\data\root\Work\Notes\Sub\_list.md")]
    [InlineData(@"C:\data\root\Work\Notes\.hidden\0001-x.md")]
    public void Ignores_paths_outside_the_model(string path)
    {
        DataPath.Classify(Root, path).Kind.Should().Be(DataPathKind.Ignored);
    }

    /// <summary>Sub-folders of a notes list: their item files belong to the list; the folders themselves (and _folder.md) mean "reload the list".</summary>
    [Theory]
    [InlineData(@"C:\data\root\Work\Notes\Sub", DataPathKind.ListFolder, @"C:\data\root\Work\Notes")]
    [InlineData(@"C:\data\root\Work\Notes\Sub\Deeper", DataPathKind.ListFolder, @"C:\data\root\Work\Notes")]
    [InlineData(@"C:\data\root\Work\Notes\Sub\_folder.md", DataPathKind.ListFolder, @"C:\data\root\Work\Notes")]
    [InlineData(@"C:\data\root\Work\Notes\Sub\0001-x.md", DataPathKind.ItemFile, @"C:\data\root\Work\Notes\Sub\0001-x.md")]
    [InlineData(@"C:\data\root\Work\Notes\Sub\Deeper\0007-y.md", DataPathKind.ItemFile, @"C:\data\root\Work\Notes\Sub\Deeper\0007-y.md")]
    public void Classifies_paths_inside_note_folders(string path, DataPathKind kind, string infoPath)
    {
        var info = DataPath.Classify(Root, path);

        info.Kind.Should().Be(kind);
        info.Path.Should().Be(infoPath);
        info.ProjectPath.Should().Be(@"C:\data\root\Work");
        info.ListPath.Should().Be(@"C:\data\root\Work\Notes");
    }

    [Fact]
    public void An_existing_directory_is_a_folder_even_when_named_like_a_file()
    {
        using var tmp = new TempDataFolder();
        Directory.CreateDirectory(tmp.Sub("Work", "Bugs.md"));

        DataPath.Classify(tmp.Path, tmp.Sub("Work", "Bugs.md")).Kind.Should().Be(DataPathKind.ListFolder);
        DataPath.Classify(tmp.Path, tmp.Sub("Work", "Gone.md")).Kind.Should().Be(DataPathKind.Ignored);
    }

    [Fact]
    public void Paths_are_normalized()
    {
        var info = DataPath.Classify(@"C:\data\root\", @"C:\data\root\Work\..\Work\Issues\0001-x.md");

        info.Kind.Should().Be(DataPathKind.ItemFile);
        info.Path.Should().Be(@"C:\data\root\Work\Issues\0001-x.md");
    }
}
