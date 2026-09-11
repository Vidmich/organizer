using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public class PathGuardTests
{
    [Theory]
    [InlineData("My project", "My project")]
    [InlineData("  padded  ", "padded")]
    [InlineData("Ünïcödé", "Ünïcödé")]
    [InlineData("dots.in.name", "dots.in.name")]
    public void ValidateName_accepts_ordinary_names(string input, string expected)
    {
        PathGuard.ValidateName(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData(@"C:\abs")]
    [InlineData("a:b")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a\"b")]
    [InlineData("a<b>")]
    [InlineData("a|b")]
    [InlineData("tab\there")]
    [InlineData("nul\0char")]
    public void ValidateName_rejects_unsafe_names(string? input)
    {
        var act = () => PathGuard.ValidateName(input);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void IsUnder_checks_prefix_on_path_boundaries()
    {
        string root = @"C:\data\root";

        PathGuard.IsUnder(root, @"C:\data\root").Should().BeTrue();
        PathGuard.IsUnder(root, @"C:\data\root\").Should().BeTrue();
        PathGuard.IsUnder(root, @"C:\data\root\p\l\x.md").Should().BeTrue();
        PathGuard.IsUnder(root, @"C:\DATA\ROOT\p").Should().BeTrue("Windows paths are case-insensitive");
        PathGuard.IsUnder(root, @"C:\data\root2").Should().BeFalse();
        PathGuard.IsUnder(root, @"C:\data\root\..\other").Should().BeFalse();
        PathGuard.IsUnder(root, @"C:\data").Should().BeFalse();
    }

    [Fact]
    public void Combine_validates_each_segment_and_stays_under_root()
    {
        string root = @"C:\data\root";

        PathGuard.Combine(root, "P", "L", "0001-x.md").Should().Be(@"C:\data\root\P\L\0001-x.md");

        var escape = () => PathGuard.Combine(root, "..", "x");
        escape.Should().Throw<ArgumentException>();

        var rooted = () => PathGuard.Combine(root, @"D:\x");
        rooted.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EnsureUnder_throws_for_outside_paths()
    {
        var act = () => PathGuard.EnsureUnder(@"C:\data\root", @"C:\data\other\x.md");

        act.Should().Throw<ArgumentException>().WithMessage("*outside*");
    }
}
