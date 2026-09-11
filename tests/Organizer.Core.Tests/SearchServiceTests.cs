using System.Diagnostics;
using Organizer.Core.Model;
using Organizer.Core.Search;
using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public sealed class SearchServiceTests : IAsyncLifetime
{
    private readonly TempDataFolder _tmp = new();
    private readonly TestTimeProvider _time = new(new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly OrganizerRepository _repo;
    private SearchService _search = null!;
    private Project _work = null!;
    private Project _home = null!;
    private ItemList _bugs = null!;
    private ItemList _todo = null!;
    private ItemList _notes = null!;

    public SearchServiceTests()
    {
        _repo = new OrganizerRepository(_tmp.NewStore(_time));
    }

    public async Task InitializeAsync()
    {
        await _repo.LoadAsync();
        _search = new SearchService(_repo);
        _work = await _repo.CreateProjectAsync("Work");
        _home = await _repo.CreateProjectAsync("Home");
        _bugs = await _repo.CreateListAsync(_work, "Bugs", ListType.Issues);
        _todo = await _repo.CreateListAsync(_work, "Todo", ListType.Tasks);
        _notes = await _repo.CreateListAsync(_home, "Notes", ListType.Notes);
    }

    public Task DisposeAsync()
    {
        _search.Dispose();
        _tmp.Dispose();
        return Task.CompletedTask;
    }

    private async Task<Item> Add(ItemList list, Item template)
    {
        _time.Advance(TimeSpan.FromMinutes(1));
        return await _repo.CreateItemAsync(list, template);
    }

    private IReadOnlyList<SearchHit> Find(string query) => _search.Search(SearchQuery.Parse(query));

    private IEnumerable<string> Titles(string query) => Find(query).Select(h => h.Item.Title);

    // ---------------------------------------------------------------- matching

    [Fact]
    public async Task Matches_part_of_a_word_in_the_body_of_another_project()
    {
        await Add(_bugs, new Issue { Title = "Login fails" });
        await Add(_notes, new Note { Title = "Shopping", Body = "Remember the marmalade for breakfast." });

        var hits = Find("marmal");

        hits.Should().ContainSingle().Which.Item.Title.Should().Be("Shopping");
        hits[0].Field.Should().Be(SearchField.Body);
        hits[0].Project!.Name.Should().Be("Home");
    }

    [Fact]
    public async Task All_terms_must_match_in_any_field()
    {
        await Add(_bugs, new Issue { Title = "Crash on start", Labels = ["ui"], Body = "Happens after login." });
        await Add(_bugs, new Issue { Title = "Crash on exit", Body = "Only on Tuesdays." });

        Titles("crash").Should().BeEquivalentTo("Crash on start", "Crash on exit");
        Titles("crash login").Should().Equal("Crash on start");
        Titles("crash ui").Should().Equal("Crash on start");
        Titles("crash banana").Should().BeEmpty();
        Titles("CRASH Login").Should().Equal(["Crash on start"], "matching is case-insensitive");
    }

    [Fact]
    public async Task Hash_id_matches_the_item_id_only()
    {
        Item first = await Add(_bugs, new Issue { Title = "First" });
        await Add(_bugs, new Issue { Title = "Second #1 mention" });
        await Add(_todo, new TaskItem { Title = "Task one" });

        Find($"#{first.Id}").Select(h => h.Item).Should().BeEquivalentTo([first, _todo.Items[0]], "ids are per list");
        Titles($"#{first.Id} first").Should().Equal("First");
        Titles("#99").Should().BeEmpty();
        Titles("#abc").Should().BeEmpty("'#abc' is a plain term");
    }

    [Fact]
    public async Task Quoted_phrase_matches_as_a_whole()
    {
        await Add(_notes, new Note { Title = "A", Body = "green apple pie" });
        await Add(_notes, new Note { Title = "B", Body = "apple and green tea" });

        Titles("\"green apple\"").Should().Equal("A");
        Titles("green apple").Should().BeEquivalentTo("A", "B");
    }

    // ---------------------------------------------------------------- ranking

    [Fact]
    public async Task Title_beats_label_beats_body_then_newest_first()
    {
        await Add(_notes, new Note { Title = "Older body", Body = "widget inside" });
        await Add(_notes, new Note { Title = "Newer body", Body = "another widget" });
        await Add(_bugs, new Issue { Title = "Labelled", Labels = ["widget"] });
        await Add(_todo, new TaskItem { Title = "The widget task", Tags = ["misc"] });
        await Add(_bugs, new Issue { Title = "Widget first" });

        var hits = Find("widget");

        hits.Select(h => h.Item.Title).Should().Equal("Widget first", "The widget task", "Labelled", "Newer body", "Older body");
        hits.Select(h => h.Field).Should().Equal(SearchField.Title, SearchField.Title, SearchField.Label, SearchField.Body, SearchField.Body);
        hits[0].Score.Should().BeGreaterThan(hits[1].Score, "a title starting with the term ranks first");
        hits[1].Score.Should().BeGreaterThan(hits[2].Score);
        hits[2].Score.Should().BeGreaterThan(hits[3].Score);
        hits[3].Score.Should().Be(hits[4].Score);
    }

    [Fact]
    public async Task Scores_add_up_over_terms()
    {
        await Add(_bugs, new Issue { Title = "Alpha", Body = "beta" });
        await Add(_bugs, new Issue { Title = "Alpha beta" });

        var hits = Find("alpha beta");

        hits.Select(h => h.Item.Title).Should().Equal("Alpha beta", "Alpha");
        hits[0].Score.Should().Be(3.5 + 3);
        hits[1].Score.Should().Be(3.5 + 1);
    }

    // ---------------------------------------------------------------- snippets

    [Fact]
    public async Task Snippet_surrounds_the_first_body_match()
    {
        string before = string.Join(' ', Enumerable.Repeat("lorem", 30));
        string after = string.Join(' ', Enumerable.Repeat("ipsum", 30));
        await Add(_notes, new Note { Title = "Long", Body = $"{before}\nNEEDLE here\n{after}" });

        SearchHit hit = Find("needle").Single();

        hit.Snippet.Should().StartWith("…").And.EndWith("…").And.Contain("NEEDLE here");
        hit.Snippet.Should().NotContain("\n");
        hit.Snippet.Length.Should().BeLessThanOrEqualTo(2 * SearchMatcher.SnippetRadius + "NEEDLE".Length + 2);
    }

    [Fact]
    public async Task Snippet_has_no_ellipsis_when_the_body_is_short()
    {
        await Add(_notes, new Note { Title = "Short", Body = "just a needle" });

        Find("needle").Single().Snippet.Should().Be("just a needle");
    }

    [Fact]
    public async Task Snippet_shows_the_body_start_for_title_matches_and_is_empty_without_body()
    {
        await Add(_bugs, new Issue { Title = "Needle", Body = "Some\r\ncontext   lines." });
        await Add(_bugs, new Issue { Title = "Needle two" });

        var hits = Find("needle");

        hits.Single(h => h.Item.Title == "Needle").Snippet.Should().Be("Some context lines.");
        hits.Single(h => h.Item.Title == "Needle two").Snippet.Should().BeEmpty();
    }

    [Fact]
    public async Task Snippet_drops_markdown_heading_markers()
    {
        await Add(_notes, new Note { Title = "Doc", Body = "## Setup\n\nInstall the needle first.\n### Not # a heading" });

        Find("needle").Single().Snippet.Should().Be("Setup Install the needle first. Not # a heading");
    }

    // ---------------------------------------------------------------- filters

    [Fact]
    public async Task Status_and_type_prefixes_restrict_to_open_issues()
    {
        await Add(_bugs, new Issue { Title = "Open crash", Status = IssueStatus.Open });
        await Add(_bugs, new Issue { Title = "Closed crash", Status = IssueStatus.Closed });
        await Add(_todo, new TaskItem { Title = "Task crash" });
        await Add(_notes, new Note { Title = "Note crash" });

        Titles("status:open type:issues crash").Should().Equal("Open crash");
        Titles("status:closed crash").Should().Equal("Closed crash");
        Titles("type:tasks crash").Should().Equal("Task crash");
        Titles("crash").Should().HaveCount(4);
    }

    [Fact]
    public async Task Is_open_and_is_done_cover_tasks_and_issues_but_not_notes()
    {
        await Add(_todo, new TaskItem { Title = "Task open" });
        await Add(_todo, new TaskItem { Title = "Task done", Done = true });
        await Add(_bugs, new Issue { Title = "Issue open", Status = IssueStatus.InProgress });
        await Add(_bugs, new Issue { Title = "Issue done", Status = IssueStatus.Resolved });
        await Add(_notes, new Note { Title = "Note open" });

        Titles("is:open").Should().BeEquivalentTo("Task open", "Issue open");
        Titles("is:done").Should().BeEquivalentTo("Task done", "Issue done");
        Titles("is:open task").Should().Equal("Task open");
    }

    [Fact]
    public async Task Project_label_and_priority_filters()
    {
        await Add(_bugs, new Issue { Title = "Work ui", Labels = ["UI", "backend"], Priority = Priority.High });
        await Add(_todo, new TaskItem { Title = "Work tagged", Tags = ["ui"], Priority = Priority.Low });
        await Add(_notes, new Note { Title = "Home ui", Tags = ["ui"] });

        Titles("project:work ui").Should().BeEquivalentTo("Work ui", "Work tagged");
        Titles("project:\"No project\" ui").Should().BeEmpty();
        Titles("label:ui").Should().BeEquivalentTo("Work ui", "Work tagged", "Home ui");
        Titles("label:back").Should().BeEmpty("label filters match whole labels");
        Titles("priority:high").Should().Equal("Work ui");
        Titles("priority:low").Should().Equal("Work tagged");
    }

    [Fact]
    public async Task Filters_alone_list_matching_items_newest_first()
    {
        await Add(_todo, new TaskItem { Title = "Older" });
        await Add(_todo, new TaskItem { Title = "Newer" });
        await Add(_todo, new TaskItem { Title = "Done", Done = true });

        var hits = Find("type:tasks is:open");

        hits.Select(h => h.Item.Title).Should().Equal("Newer", "Older");
        hits.Should().AllSatisfy(h => h.Field.Should().Be(SearchField.None));
        hits.Should().AllSatisfy(h => h.Score.Should().Be(0));
    }

    [Fact]
    public async Task Empty_query_returns_nothing_and_limit_caps_results()
    {
        for (int i = 0; i < 5; i++)
        {
            await Add(_notes, new Note { Title = $"Note {i}", Body = "same" });
        }

        _search.Search(new SearchQuery()).Should().BeEmpty();
        _search.Search(SearchQuery.Parse("   ")).Should().BeEmpty();
        _search.Search(new SearchQuery { Text = "same", Limit = 2 }).Should().HaveCount(2);
        _search.Search(new SearchQuery { Text = "same", Limit = 0 }).Should().HaveCount(5, "zero means no limit");
    }

    // ---------------------------------------------------------------- index maintenance

    [Fact]
    public async Task Index_follows_item_events()
    {
        _search.IndexedCount.Should().Be(0);
        Item item = await Add(_bugs, new Issue { Title = "Tracked", Labels = ["one"] });
        _search.IndexedCount.Should().Be(1);
        Titles("label:one").Should().Equal("Tracked");

        item.Title = "Renamed";
        ((Issue)item).Labels = ["two"];
        await _repo.SaveItemAsync(item);
        Titles("label:one").Should().BeEmpty("labels are re-read on ItemChanged");
        Titles("label:two").Should().Equal("Renamed");

        Item moved = await _repo.MoveItemAsync(item, _notes);
        _search.IndexedCount.Should().Be(1);
        Find("renamed").Single().Item.Should().BeSameAs(moved);

        await _repo.DeleteItemAsync(moved);
        _search.IndexedCount.Should().Be(0);
        Titles("renamed").Should().BeEmpty();
    }

    [Fact]
    public async Task Index_follows_list_and_project_removal_and_renames()
    {
        await Add(_bugs, new Issue { Title = "In bugs" });
        await Add(_todo, new TaskItem { Title = "In todo" });
        await Add(_notes, new Note { Title = "In notes" });
        _search.IndexedCount.Should().Be(3);

        await _repo.RenameProjectAsync(_work, "Office");
        Titles("project:office in").Should().BeEquivalentTo("In bugs", "In todo");

        await _repo.DeleteListAsync(_bugs);
        _search.IndexedCount.Should().Be(2);
        Titles("in").Should().BeEquivalentTo("In todo", "In notes");

        await _repo.DeleteProjectAsync(_work);
        _search.IndexedCount.Should().Be(1);
        Titles("in").Should().Equal("In notes");
    }

    [Fact]
    public async Task Index_is_rebuilt_on_reload_and_external_changes()
    {
        Item original = await Add(_bugs, new Issue { Title = "Before" });
        _tmp.WriteFile("Work/Bugs/0002-external.md", "---\nid: 2\ntitle: External\n---\nadded on disk\n");
        File.WriteAllText(original.FilePath, "---\nid: 1\ntitle: Edited outside\n---\n");

        await _repo.SyncAsync([_tmp.Sub("Work", "Bugs", "0002-external.md"), original.FilePath]);

        _search.IndexedCount.Should().Be(2);
        Titles("external").Should().Equal("External");
        Titles("outside").Should().Equal("Edited outside");
        Titles("before").Should().BeEmpty("the replaced instance is dropped");

        await _repo.LoadAsync();
        _search.IndexedCount.Should().Be(2);
        Titles("outside").Should().Equal("Edited outside");
    }

    [Fact]
    public async Task Service_created_after_load_indexes_existing_items_and_stops_on_dispose()
    {
        await Add(_bugs, new Issue { Title = "Existing" });

        using var late = new SearchService(_repo);
        late.IndexedCount.Should().Be(1);
        late.Search(SearchQuery.Parse("existing")).Should().ContainSingle();

        late.Dispose();
        await Add(_bugs, new Issue { Title = "After dispose" });
        late.IndexedCount.Should().Be(1);
        _search.IndexedCount.Should().Be(2);
    }

    [Fact]
    public async Task Five_thousand_items_search_well_under_100ms()
    {
        var bulk = new OrganizerRepository(_tmp.NewStore(_time));
        await bulk.LoadAsync();
        Project project = await bulk.CreateProjectAsync("Bulk");
        ItemList list = await bulk.CreateListAsync(project, "Notes", ListType.Notes);
        var words = new[] { "alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta" };
        for (int i = 0; i < 5000; i++)
        {
            string body = string.Join(' ', Enumerable.Range(0, 80).Select(j => words[(i + j) % words.Length]));
            list.Items.Add(new Note { Id = i + 1, Title = $"Note {i} {words[i % words.Length]}", Body = body, List = list, Updated = _time.GetUtcNow().AddSeconds(i) });
        }

        using var search = new SearchService(bulk);
        search.IndexedCount.Should().Be(5000);
        search.Search(SearchQuery.Parse("theta")); // warm up

        var watch = Stopwatch.StartNew();
        var hits = search.Search(new SearchQuery { Text = "theta epsilon", Limit = 0 });
        watch.Stop();

        hits.Should().HaveCount(5000);
        // Coverage instrumentation (coverlet injects a tracker type into the assembly) slows the hot loop several times over.
        bool instrumented = typeof(SearchService).Assembly.GetTypes().Any(t => t.Namespace == "Coverlet.Core.Instrumentation.Tracker");
        watch.ElapsedMilliseconds.Should().BeLessThan(instrumented ? 1000 : 100);
    }
}
