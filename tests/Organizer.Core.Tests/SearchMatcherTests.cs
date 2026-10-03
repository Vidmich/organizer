using Organizer.Core.Model;
using Organizer.Core.Search;

namespace Organizer.Core.Tests;

public class SearchMatcherTests
{
    private static readonly string[] Words = ["crash", "login", "zebra", "ui", "save", "Window", "milestone", "#3", "#12", "\"save button\""];

    private static readonly string[] Filters =
    [
        "", "type:issues", "type:tasks", "status:open", "status:closed", "priority:high", "label:bug", "label:ui", "is:open", "is:done", "project:P", "project:Other",
    ];

    [Fact]
    public void IsMatch_agrees_with_Match_on_random_items_and_queries()
    {
        var random = new Random(11);
        var project = new Project("P", @"C:\P");
        var issues = new ItemList(project, "Bugs", ListType.Issues, @"C:\P\Bugs");
        var tasks = new ItemList(project, "Todo", ListType.Tasks, @"C:\P\Todo");
        var items = new List<Item>();
        for (int i = 1; i <= 60; i++)
        {
            string title = string.Join(' ', Enumerable.Range(0, random.Next(0, 4)).Select(_ => Words[random.Next(5)]));
            string body = string.Join(' ', Enumerable.Range(0, random.Next(0, 6)).Select(_ => random.Next(3) == 0 ? "save button" : Words[random.Next(7)]));
            Item item = random.Next(2) == 0
                ? new Issue
                {
                    Id = i, Title = title, Body = body, List = issues,
                    Status = (IssueStatus)random.Next(4), Priority = (Priority)random.Next(4),
                    Labels = random.Next(2) == 0 ? ["bug"] : [], Tags = random.Next(2) == 0 ? ["ui"] : [],
                }
                : new TaskItem
                {
                    Id = i, Title = title, Body = body, List = tasks,
                    Done = random.Next(2) == 0, Priority = (Priority)random.Next(4), Tags = random.Next(2) == 0 ? ["ui", "zebra"] : [],
                };
            items.Add(item);
        }

        for (int round = 0; round < 400; round++)
        {
            string text = string.Join(' ', Enumerable.Range(0, random.Next(0, 3)).Select(_ => Words[random.Next(Words.Length)]));
            string query = $"{Filters[random.Next(Filters.Length)]} {text}".Trim();
            var matcher = new SearchMatcher(SearchQuery.Parse(query));
            foreach (Item item in items)
            {
                matcher.IsMatch(item).Should().Be(matcher.Match(item) is not null, $"query '{query}', item #{item.Id} '{item.Title}' / '{item.Body}'");
            }
        }
    }

    [Fact]
    public void An_empty_query_matches_everything()
    {
        var matcher = new SearchMatcher(SearchQuery.Parse("  "));

        matcher.IsMatch(new Note { Title = "" }).Should().BeTrue();
        matcher.IsMatch(new Issue { Status = IssueStatus.Closed }).Should().BeTrue();
    }

    [Fact]
    public void Terms_match_title_body_tags_and_labels()
    {
        var issue = new Issue { Id = 3, Title = "Crash", Body = "on save", Labels = ["regression"], Tags = ["ui"] };

        new SearchMatcher(SearchQuery.Parse("crash")).IsMatch(issue).Should().BeTrue();
        new SearchMatcher(SearchQuery.Parse("SAVE")).IsMatch(issue).Should().BeTrue();
        new SearchMatcher(SearchQuery.Parse("regress")).IsMatch(issue).Should().BeTrue();
        new SearchMatcher(SearchQuery.Parse("ui crash #3")).IsMatch(issue).Should().BeTrue();
        new SearchMatcher(SearchQuery.Parse("#4")).IsMatch(issue).Should().BeFalse();
        new SearchMatcher(SearchQuery.Parse("crash zebra")).IsMatch(issue).Should().BeFalse("every term must occur");
        new SearchMatcher(SearchQuery.Parse("label:regression")).IsMatch(issue).Should().BeTrue();
        new SearchMatcher(SearchQuery.Parse("label:ui")).IsMatch(issue).Should().BeTrue("tags count as labels");
        new SearchMatcher(SearchQuery.Parse("label:regress")).IsMatch(issue).Should().BeFalse("a label filter is exact");
    }
}
