using Organizer.Core.Model;
using Organizer.Core.Search;

namespace Organizer.Core.Tests;

public sealed class SearchQueryTests
{
    [Fact]
    public void Plain_text_becomes_terms()
    {
        var q = SearchQuery.Parse("  crash   on start ");

        q.Text.Should().Be("crash on start");
        q.Terms.Should().Equal("crash", "on", "start");
        q.HasFilters.Should().BeFalse();
        q.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public void Empty_or_whitespace_input_is_empty()
    {
        SearchQuery.Parse(null).IsEmpty.Should().BeTrue();
        SearchQuery.Parse("   ").IsEmpty.Should().BeTrue();
        new SearchQuery().IsEmpty.Should().BeTrue();
        new SearchQuery { Type = ListType.Notes }.IsEmpty.Should().BeFalse("a filter alone is a query");
    }

    [Fact]
    public void Prefixes_are_extracted_and_removed_from_text()
    {
        var q = SearchQuery.Parse("status:open type:issues crash");

        q.Status.Should().Be(IssueStatus.Open);
        q.Type.Should().Be(ListType.Issues);
        q.Text.Should().Be("crash");
        q.Terms.Should().Equal("crash");
    }

    [Theory]
    [InlineData("STATUS:In-Progress", IssueStatus.InProgress)]
    [InlineData("status:inprogress", IssueStatus.InProgress)]
    [InlineData("status:Resolved", IssueStatus.Resolved)]
    [InlineData("status:closed", IssueStatus.Closed)]
    [InlineData("status:archived", IssueStatus.Archived)]
    public void Status_values_use_front_matter_names_case_insensitively(string input, IssueStatus expected)
    {
        var q = SearchQuery.Parse(input);

        q.Status.Should().Be(expected);
        q.Text.Should().BeEmpty();
    }

    [Fact]
    public void Type_priority_label_and_project_prefixes()
    {
        var q = SearchQuery.Parse("type:tasks priority:high label:ui project:Work due");

        q.Type.Should().Be(ListType.Tasks);
        q.Priority.Should().Be(Priority.High);
        q.Label.Should().Be("ui");
        q.Project.Should().Be("Work");
        q.Text.Should().Be("due");
    }

    [Fact]
    public void Is_prefix_maps_to_done()
    {
        SearchQuery.Parse("is:done").Done.Should().BeTrue();
        SearchQuery.Parse("is:closed").Done.Should().BeTrue();
        SearchQuery.Parse("is:open").Done.Should().BeFalse();
        SearchQuery.Parse("is:OPEN x").Text.Should().Be("x");
    }

    [Fact]
    public void Quoted_values_and_phrases_keep_their_spaces()
    {
        var q = SearchQuery.Parse("project:\"No project\" \"exact phrase\" other");

        q.Project.Should().Be("No project");
        q.Terms.Should().Equal("exact phrase", "other");
        q.Text.Should().Be("\"exact phrase\" other");
    }

    [Theory]
    [InlineData("type:bogus")]
    [InlineData("status:banana")]
    [InlineData("is:maybe")]
    [InlineData("priority:")]
    [InlineData(":open")]
    [InlineData("http://example.com")]
    public void Unknown_prefixes_and_values_stay_text(string input)
    {
        var q = SearchQuery.Parse(input);

        q.HasFilters.Should().BeFalse();
        q.Terms.Should().Equal(input);
    }

    [Fact]
    public void Later_prefixes_win()
    {
        var q = SearchQuery.Parse("type:issues type:notes");

        q.Type.Should().Be(ListType.Notes);
        q.Text.Should().BeEmpty();
    }

    [Fact]
    public void ToString_round_trips_through_Parse()
    {
        var q = new SearchQuery
        {
            Text = "crash \"on start\"",
            Project = "No project",
            Type = ListType.Issues,
            Status = IssueStatus.InProgress,
            Priority = Priority.Critical,
            Label = "ui",
            Done = false,
        };

        string text = q.ToString();

        text.Should().Be("project:\"No project\" type:issues status:in-progress priority:critical label:ui is:open crash \"on start\"");
        SearchQuery.Parse(text).Should().Be(q);
    }

    [Fact]
    public void Limit_defaults_to_50()
    {
        SearchQuery.Parse("x").Limit.Should().Be(SearchQuery.DefaultLimit).And.Be(50);
    }
}
