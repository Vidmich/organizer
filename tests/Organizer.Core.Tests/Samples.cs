namespace Organizer.Core.Tests;

/// <summary>Access to the sample .md files copied next to the test assembly.</summary>
public static class Samples
{
    public static string Dir { get; } = Path.Combine(AppContext.BaseDirectory, "Samples");

    public static string PathOf(string name) => Path.Combine(Dir, name);

    public static string Read(string name) => File.ReadAllText(PathOf(name));

    public static IEnumerable<string> All() =>
        Directory.EnumerateFiles(Dir, "*.md").Select(Path.GetFileName)!;

    /// <summary>Samples in canonical format that must survive parse→write byte-for-byte.</summary>
    public static IEnumerable<object[]> Canonical() =>
        new[]
        {
            "issue-full.md", "task-with-parent.md", "task-milestone.md", "note.md",
            "unknown-keys.md", "crlf.md", "0009-mismatch.md", "quoted-title.md",
            "_list.md", "_project.md", "no-front-matter.md",
        }.Select(n => new object[] { n });
}
