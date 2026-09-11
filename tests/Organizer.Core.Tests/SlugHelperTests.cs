using Organizer.Core;

namespace Organizer.Core.Tests;

public class SlugHelperTests
{
    [Theory]
    [InlineData("Crash on start", "crash-on-start")]
    [InlineData("  Login   fails!!  ", "login-fails")]
    [InlineData("Ünïcödé Ça va — déjà", "unicode-ca-va-deja")]
    [InlineData("C# & .NET 10", "c-net-10")]
    [InlineData("---", "item")]
    [InlineData("", "item")]
    [InlineData(null, "item")]
    [InlineData("日本語", "item")]
    [InlineData("v1.2.3", "v1-2-3")]
    public void ToSlug_produces_lowercase_ascii_dashed(string? input, string expected)
    {
        SlugHelper.ToSlug(input).Should().Be(expected);
    }

    [Fact]
    public void ToSlug_caps_length_without_trailing_dash()
    {
        string longTitle = string.Join(' ', Enumerable.Repeat("word", 30));

        string slug = SlugHelper.ToSlug(longTitle);

        slug.Length.Should().BeLessThanOrEqualTo(SlugHelper.MaxSlugLength);
        slug.Should().NotEndWith("-");
        slug.Should().StartWith("word-word");
    }

    [Theory]
    [InlineData(12, "Crash on start", "0012-crash-on-start.md")]
    [InlineData(1, "", "0001-item.md")]
    [InlineData(12345, "big", "12345-big.md")]
    public void ToItemFileName_pads_id_to_four_digits(int id, string title, string expected)
    {
        SlugHelper.ToItemFileName(id, title).Should().Be(expected);
    }

    [Theory]
    [InlineData("0012-crash-on-start.md", true, 12, "crash-on-start")]
    [InlineData("12-crash.md", true, 12, "crash")]
    [InlineData("0003.md", true, 3, "")]
    [InlineData(@"C:\data\P\Issues\0007-x.md", true, 7, "x")]
    [InlineData("_list.md", false, 0, "")]
    [InlineData("readme.md", false, 0, "")]
    [InlineData("0012-crash.txt", false, 0, "")]
    [InlineData("-12.md", false, 0, "")]
    public void TryParseItemFileName(string name, bool ok, int id, string slug)
    {
        SlugHelper.TryParseItemFileName(name, out int parsedId, out string parsedSlug).Should().Be(ok);
        if (ok)
        {
            parsedId.Should().Be(id);
            parsedSlug.Should().Be(slug);
        }
    }

    [Theory]
    [InlineData("crash-on-start", "Crash on start")]
    [InlineData("", "")]
    [InlineData("x", "X")]
    public void SlugToTitle(string slug, string expected)
    {
        SlugHelper.SlugToTitle(slug).Should().Be(expected);
    }

    [Theory]
    [InlineData("My Project", "My Project")]
    [InlineData("Ünïcödé project", "Ünïcödé project")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "abcdefghij")]
    [InlineData("  trailing dots... ", "trailing dots")]
    [InlineData("CON", "CON_")]
    [InlineData("nul.txt", "nul.txt_")]
    [InlineData("com1", "com1_")]
    [InlineData("_hidden", "hidden")]
    [InlineData("___", "Untitled")]
    [InlineData("", "Untitled")]
    [InlineData(null, "Untitled")]
    [InlineData("..", "Untitled")]
    [InlineData("tab\there", "tabhere")]
    public void ToFolderName_sanitizes_for_windows(string? input, string expected)
    {
        SlugHelper.ToFolderName(input).Should().Be(expected);
    }

    [Fact]
    public void ToFolderName_caps_length()
    {
        string name = new('x', 300);

        SlugHelper.ToFolderName(name).Length.Should().Be(SlugHelper.MaxFolderNameLength);
    }
}
