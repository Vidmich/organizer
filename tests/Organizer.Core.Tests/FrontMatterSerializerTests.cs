using Organizer.Core.Markdown;

namespace Organizer.Core.Tests;

public class FrontMatterSerializerTests
{
    [Theory]
    [MemberData(nameof(Samples.Canonical), MemberType = typeof(Samples))]
    public void Parse_then_write_is_byte_for_byte_identical(string sample)
    {
        string original = Samples.Read(sample);

        string rewritten = FrontMatterSerializer.Write(FrontMatterSerializer.Parse(original));

        rewritten.Should().Be(original, because: $"{sample} is in canonical format");
    }

    [Theory]
    [MemberData(nameof(Samples.Canonical), MemberType = typeof(Samples))]
    public void Parse_of_written_output_yields_equal_front_matter_and_body(string sample)
    {
        var first = FrontMatterSerializer.Parse(Samples.Read(sample));

        var second = FrontMatterSerializer.Parse(FrontMatterSerializer.Write(first));

        second.Body.Should().Be(first.Body);
        second.HasFrontMatter.Should().Be(first.HasFrontMatter);
        second.LineEnding.Should().Be(first.LineEnding);
        second.FrontMatter.Should().BeEquivalentTo(first.FrontMatter, o => o.WithStrictOrdering());
    }

    [Fact]
    public void Plain_scalars_get_natural_clr_types_and_quoted_stay_strings()
    {
        var doc = FrontMatterSerializer.Parse(
            "---\nint: 3\nneg: -7\nbig: 12345678901\nfloat: 0.5\nexp: 1e3\nyes: true\nno: FALSE\n" +
            "nothing: null\ntilde: ~\nempty:\nquoted: \"3\"\nsingle: 'true'\nlead: 0012\ndate: 2026-10-01\n---\n");

        doc.FrontMatter["int"].Should().Be(3);
        doc.FrontMatter["neg"].Should().Be(-7);
        doc.FrontMatter["big"].Should().Be(12345678901L);
        doc.FrontMatter["float"].Should().Be(0.5);
        doc.FrontMatter["exp"].Should().Be(1000.0);
        doc.FrontMatter["yes"].Should().Be(true);
        doc.FrontMatter["no"].Should().Be(false);
        doc.FrontMatter["nothing"].Should().BeNull();
        doc.FrontMatter["tilde"].Should().BeNull();
        doc.FrontMatter["empty"].Should().BeNull();
        doc.FrontMatter["quoted"].Should().Be("3");
        doc.FrontMatter["single"].Should().Be("true");
        doc.FrontMatter["lead"].Should().Be("0012");
        doc.FrontMatter["date"].Should().Be("2026-10-01");
    }

    [Fact]
    public void Writer_quotes_strings_that_would_otherwise_change_type_or_break_yaml()
    {
        var doc = new MarkdownDocument();
        doc.FrontMatter["a"] = "3";
        doc.FrontMatter["b"] = "true";
        doc.FrontMatter["c"] = "has: colon";
        doc.FrontMatter["d"] = "trailing #hash";
        doc.FrontMatter["e"] = "- dash first";
        doc.FrontMatter["f"] = "";
        doc.FrontMatter["g"] = "line\nbreak";
        doc.FrontMatter["h"] = "plain text is fine";
        doc.FrontMatter["i"] = 3.0;

        string text = FrontMatterSerializer.Write(doc);

        text.Should().Be(
            "---\na: \"3\"\nb: \"true\"\nc: \"has: colon\"\nd: \"trailing #hash\"\ne: \"- dash first\"\n" +
            "f: \"\"\ng: \"line\\nbreak\"\nh: plain text is fine\ni: 3.0\n---\n");

        var back = FrontMatterSerializer.Parse(text);
        back.FrontMatter.Should().BeEquivalentTo(doc.FrontMatter, o => o.WithStrictOrdering());
    }

    [Fact]
    public void Missing_front_matter_becomes_body_only_document()
    {
        var doc = FrontMatterSerializer.Parse("# Hello\n\nWorld\n");

        doc.HasFrontMatter.Should().BeFalse();
        doc.FrontMatter.Should().BeEmpty();
        doc.Body.Should().Be("# Hello\n\nWorld\n");
        FrontMatterSerializer.Write(doc).Should().Be("# Hello\n\nWorld\n");
    }

    [Fact]
    public void Unclosed_front_matter_is_treated_as_body()
    {
        var doc = FrontMatterSerializer.Parse("---\ntitle: x\nno closing delimiter\n");

        doc.HasFrontMatter.Should().BeFalse();
        doc.Body.Should().StartWith("---\n");
    }

    [Fact]
    public void Empty_front_matter_block_is_preserved()
    {
        var doc = FrontMatterSerializer.Parse("---\n---\n\nBody\n");

        doc.HasFrontMatter.Should().BeTrue();
        doc.FrontMatter.Should().BeEmpty();
        doc.Body.Should().Be("Body\n");
        FrontMatterSerializer.Write(doc).Should().Be("---\n---\n\nBody\n");
    }

    [Theory]
    [InlineData("---", "")]
    [InlineData("---\n---", "")]
    [InlineData("---\n...\nBody\n", "Body\n")]
    public void Delimiter_only_files_and_the_yaml_end_marker_are_accepted(string text, string expectedBody)
    {
        var doc = FrontMatterSerializer.Parse(text);

        doc.HasFrontMatter.Should().BeTrue();
        doc.FrontMatter.Should().BeEmpty();
        doc.Body.Should().Be(expectedBody);
    }

    [Fact]
    public void Writer_formats_every_supported_value_shape()
    {
        var doc = new MarkdownDocument { HasFrontMatter = true };
        doc.FrontMatter["nan"] = double.NaN;
        doc.FrontMatter["inf"] = double.PositiveInfinity;
        doc.FrontMatter["ninf"] = double.NegativeInfinity;
        doc.FrontMatter["whole"] = 2.0;
        doc.FrontMatter["single"] = 1.5f;
        doc.FrontMatter["money"] = 9.99m;
        doc.FrontMatter["small"] = (short)7;
        doc.FrontMatter["day"] = new DateOnly(2026, 9, 11);
        doc.FrontMatter["local"] = new DateTime(2026, 9, 11, 8, 30, 0, DateTimeKind.Utc);
        doc.FrontMatter["precise"] = new DateTimeOffset(2026, 9, 11, 8, 30, 0, 250, TimeSpan.Zero);
        doc.FrontMatter["kind"] = Model.IssueStatus.InProgress;
        doc.FrontMatter["empty"] = new Dictionary<string, object?>();
        doc.FrontMatter["nested"] = new Dictionary<string, object?> { ["a"] = 1, ["b"] = new List<object?> { "x", null } };
        doc.FrontMatter["rows"] = new List<object?>
        {
            new Dictionary<string, object?> { ["k"] = "v", ["n"] = 2 },
            new Dictionary<string, object?>(),
            new List<object?> { 1, 2 },
            "plain",
            null,
        };
        doc.FrontMatter["escaped"] = "tab\there \"quoted\" back\\slash\nline\rcr \u0001bell";
        doc.FrontMatter["flow"] = new List<object?> { "a,b", "[x]", "{y}", " lead", "trail " };
        doc.FrontMatter["nothing"] = null;

        string text = FrontMatterSerializer.Write(doc);

        text.Should().Be(
            "---\n" +
            "nan: .nan\n" +
            "inf: .inf\n" +
            "ninf: -.inf\n" +
            "whole: 2.0\n" +
            "single: 1.5\n" +
            "money: 9.99\n" +
            "small: 7\n" +
            "day: 2026-09-11\n" +
            "local: 2026-09-11T08:30:00+00:00\n" +
            "precise: 2026-09-11T08:30:00.25+00:00\n" +
            "kind: in-progress\n" +
            "empty: {}\n" +
            "nested:\n" +
            "  a: 1\n" +
            "  b: [x, null]\n" +
            "rows:\n" +
            "  - k: v\n" +
            "    n: 2\n" +
            "  - {}\n" +
            "  - [1, 2]\n" +
            "  - plain\n" +
            "  - null\n" +
            "escaped: \"tab\\there \\\"quoted\\\" back\\\\slash\\nline\\rcr \\u0001bell\"\n" +
            "flow: [\"a,b\", \"[x]\", \"{y}\", \" lead\", \"trail \"]\n" +
            "nothing: null\n" +
            "---\n");

        var back = FrontMatterSerializer.Parse(text);
        back.FrontMatter["whole"].Should().Be(2.0);
        back.FrontMatter["small"].Should().Be(7);
        back.FrontMatter["day"].Should().Be("2026-09-11");
        back.FrontMatter["kind"].Should().Be("in-progress");
        back.FrontMatter["empty"].Should().BeAssignableTo<IDictionary<string, object?>>().Which.Should().BeEmpty();
        back.FrontMatter["nested"].Should().BeAssignableTo<IDictionary<string, object?>>().Which["b"].Should().BeEquivalentTo(new object?[] { "x", null });
        back.FrontMatter["rows"].Should().BeAssignableTo<IList<object?>>().Which.Should().HaveCount(5);
        back.FrontMatter["escaped"].Should().Be("tab\there \"quoted\" back\\slash\nline\rcr \u0001bell");
        back.FrontMatter["flow"].Should().BeEquivalentTo(new[] { "a,b", "[x]", "{y}", " lead", "trail " });
        back.FrontMatter["nothing"].Should().BeNull();
    }

    [Fact]
    public void Crlf_input_is_normalized_in_memory_and_restored_on_write()
    {
        string original = Samples.Read("crlf.md");
        original.Should().Contain("\r\n");

        var doc = FrontMatterSerializer.Parse(original);

        doc.LineEnding.Should().Be("\r\n");
        doc.Body.Should().NotContain("\r");
        doc.Body.Should().Be("This file uses CRLF.\nSecond line.\n");
        FrontMatterSerializer.Write(doc).Should().Be(original);
    }

    [Fact]
    public void Bom_is_stripped()
    {
        var doc = FrontMatterSerializer.Parse("﻿---\nid: 1\n---\n\nx\n");

        doc.HasFrontMatter.Should().BeTrue();
        doc.FrontMatter["id"].Should().Be(1);
    }

    [Fact]
    public void Malformed_yaml_reports_file_line_number()
    {
        var act = () => FrontMatterSerializer.Parse("---\nid: 1\ntitle: [unclosed\n---\n\nx\n");

        act.Should().Throw<FrontMatterSerializer.FrontMatterFormatException>()
            .Which.Line.Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public void Non_mapping_front_matter_is_rejected()
    {
        var act = () => FrontMatterSerializer.Parse("---\n- a\n- b\n---\n");

        act.Should().Throw<FrontMatterSerializer.FrontMatterFormatException>()
            .WithMessage("*mapping*");
    }

    [Fact]
    public void Nested_maps_and_lists_round_trip()
    {
        string text = "---\nmeta:\n  source: import\n  nested:\n    deep: [1, two, 3.5]\nrows:\n  - name: a\n    n: 1\n  - name: b\n    n: 2\n---\n";

        var doc = FrontMatterSerializer.Parse(text);
        string rewritten = FrontMatterSerializer.Write(doc);

        rewritten.Should().Be(text);
        var meta = doc.FrontMatter["meta"].Should().BeAssignableTo<IDictionary<string, object?>>().Subject;
        var nested = meta["nested"].Should().BeAssignableTo<IDictionary<string, object?>>().Subject;
        nested["deep"].Should().BeEquivalentTo(new object[] { 1, "two", 3.5 });
    }

    [Fact]
    public void Body_without_trailing_newline_gets_one()
    {
        var doc = new MarkdownDocument { Body = "text" };
        doc.FrontMatter["id"] = 1;

        FrontMatterSerializer.Write(doc).Should().Be("---\nid: 1\n---\n\ntext\n");
    }

    [Fact]
    public void Dates_are_written_in_iso_format()
    {
        var doc = new MarkdownDocument();
        doc.FrontMatter["due"] = new DateOnly(2026, 10, 1);
        doc.FrontMatter["created"] = new DateTimeOffset(2026, 9, 11, 10, 15, 0, TimeSpan.FromHours(2));
        doc.FrontMatter["utc"] = new DateTimeOffset(2026, 9, 11, 10, 15, 0, TimeSpan.Zero);

        FrontMatterSerializer.Write(doc).Should().Be(
            "---\ndue: 2026-10-01\ncreated: 2026-09-11T10:15:00+02:00\nutc: 2026-09-11T10:15:00+00:00\n---\n");
    }

    [Theory]
    [InlineData("# Title\n\nbody", "Title")]
    [InlineData("intro\n\n# Later heading #\n", "Later heading")]
    [InlineData("## not h1\n", null)]
    [InlineData("#no-space\n", null)]
    [InlineData("", null)]
    public void FirstHeading_finds_h1_only(string body, string? expected)
    {
        FrontMatterSerializer.FirstHeading(body).Should().Be(expected);
    }
}
