using System.Text.Json;
using ModelContextProtocol.Client;

namespace Organizer.Mcp.Tests;

/// <summary>Updates that give one field leave the others alone; invalid input gets a clear tool error; parallel calls work.</summary>
public class UpdateAndValidationTests : IClassFixture<ToolsFixture>
{
    private readonly ToolsFixture _f;

    public UpdateAndValidationTests(ToolsFixture fixture)
    {
        _f = fixture;
    }

    private McpClient Client => _f.Client;

    private Task<JsonElement> Call(string tool, object? args = null) => McpTestHost.CallAsync(Client, tool, args);

    private Task<string> CallForError(string tool, object? args = null) => McpTestHost.CallForErrorAsync(Client, tool, args);

    private async Task<string> NewProject(string suffix)
    {
        string name = $"U {suffix} {Guid.NewGuid():N}"[..24];
        await Call("create_project", new { name }); // comes with Issues, Tasks and Notes
        await Call("rename_issue_list", new { project = name, list = "Issues", newName = "Bugs" });
        await Call("rename_task_list", new { project = name, list = "Tasks", newName = "Todo" });
        return name;
    }

    private static string[] Strings(JsonElement item, string property) =>
        item.GetProperty(property).EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public async Task Updating_one_field_of_an_issue_keeps_the_others()
    {
        string project = await NewProject("issue");
        await Call("create_issue", new { project, list = "Bugs", title = "Crash", body = "Steps", priority = "high", labels = new[] { "bug" }, tags = new[] { "ui" } });

        await Call("update_issue", new { project, list = "Bugs", id = 1, body = "New steps" });
        JsonElement afterBody = await Call("get_issue", new { project, list = "Bugs", id = 1 });
        afterBody.GetProperty("title").GetString().Should().Be("Crash");
        afterBody.GetProperty("priority").GetString().Should().Be("high");
        Strings(afterBody, "labels").Should().Equal("bug");
        Strings(afterBody, "tags").Should().Equal("ui");

        await Call("update_issue", new { project, list = "Bugs", id = 1, tags = new[] { " ui ", "UI", "core", "" } });
        JsonElement afterTags = await Call("get_issue", new { project, list = "Bugs", id = 1 });
        Strings(afterTags, "tags").Should().Equal(["ui", "core"], "tags are trimmed, blanks and case-insensitive duplicates dropped");
        afterTags.GetProperty("body").GetString().Should().Be("New steps");
    }

    [Fact]
    public async Task Updating_one_field_of_a_task_keeps_the_others()
    {
        string project = await NewProject("task");
        await Call("create_milestone", new { project, list = "Todo", title = "Release" });
        await Call("create_task", new { project, list = "Todo", title = "Ship", body = "- [ ] sign", milestone = 1, due = "2026-11-01", priority = "high", tags = new[] { "rel" } });

        await Call("update_task", new { project, list = "Todo", id = 2, priority = "low" });
        await Call("update_task", new { project, list = "Todo", id = 2, tags = new[] { "later" } });
        JsonElement task = await Call("get_task", new { project, list = "Todo", id = 2 });

        task.GetProperty("priority").GetString().Should().Be("low");
        Strings(task, "tags").Should().Equal("later");
        task.GetProperty("title").GetString().Should().Be("Ship");
        task.GetProperty("body").GetString().Should().Be("- [ ] sign");
        task.GetProperty("parent").GetInt32().Should().Be(1);
        task.GetProperty("due").GetString().Should().Be("2026-11-01");
    }

    [Fact]
    public async Task List_tasks_filters_by_priority()
    {
        string project = await NewProject("prio");
        await Call("create_task", new { project, list = "Todo", title = "Low one", priority = "low" });
        await Call("create_task", new { project, list = "Todo", title = "High one", priority = "high" });

        JsonElement page = await Call("list_tasks", new { project, priority = "high" });

        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).Should().Equal("High one");
        (await CallForError("list_tasks", new { project, priority = "urgent" })).Should().Contain("priority");
    }

    [Fact]
    public async Task Updating_one_field_of_a_note_keeps_the_others()
    {
        string project = await NewProject("note");
        await Call("create_note_folder", new { project, list = "Notes", path = "Ideas" });
        await Call("create_note", new { project, list = "Notes", title = "Idea", body = "Text", folder = "Ideas", tags = new[] { "x" } });

        await Call("update_note", new { project, list = "Notes", id = 1, title = "Better idea" });
        JsonElement note = await Call("get_note", new { project, list = "Notes", id = 1 });

        note.GetProperty("title").GetString().Should().Be("Better idea");
        note.GetProperty("body").GetString().Should().Be("Text");
        note.GetProperty("folder").GetString().Should().Be("Ideas");
        Strings(note, "tags").Should().Equal("x");
    }

    [Fact]
    public async Task Invalid_links_and_folder_names_get_clear_errors()
    {
        string project = await NewProject("bad");
        await Call("create_milestone", new { project, list = "Todo", title = "Release" });
        await Call("create_task", new { project, list = "Todo", title = "Ship" });

        (await CallForError("update_task", new { project, list = "Todo", id = 2, milestone = 2 }))
            .Should().Be("A task cannot be its own milestone.");

        await Call("create_note_folder", new { project, list = "Notes", path = "Ideas" });
        (await CallForError("update_note_folder", new { project, list = "Notes", path = "Ideas", newName = "A/B" }))
            .Should().Be("newName is a single folder name; use moveTo to move the folder elsewhere.");
        (await CallForError("create_note_folder", new { project, list = "Notes", path = "/" }))
            .Should().Be("The folder path must end with the name of the new folder.");
        (await CallForError("update_note_folder", new { project, list = "Notes", path = "/", description = "x" }))
            .Should().StartWith("The top level of the list is not a folder");
    }

    [Fact]
    public async Task Search_honours_a_project_filter_in_the_query()
    {
        string project = await NewProject("search");
        string other = await NewProject("search2");
        await Call("create_issue", new { project, list = "Bugs", title = "Zebra crossing" });
        await Call("create_issue", new { project = other, list = "Bugs", title = "Zebra stripes" });

        JsonElement hits = await Call("search", new { query = $"zebra project:\"{project}\"" });

        hits.EnumerateArray().Select(h => h.GetProperty("title").GetString()).Should().Equal("Zebra crossing");
        (await CallForError("search", new { query = "zebra project:nowhere-at-all" })).Should().Contain("nowhere-at-all");
    }

    [Fact]
    public async Task Archived_projects_are_hidden_from_the_tools()
    {
        string project = await NewProject("archived");
        await Call("create_issue", new { project, list = "Bugs", title = "Quokka sighting" });
        (await Call("search", new { query = "quokka" })).EnumerateArray().Should().ContainSingle();

        await _f.Server.Repository.ArchiveProjectAsync(_f.Server.Repository.FindProject(project)!);

        (await Call("list_projects")).EnumerateArray().Select(p => p.GetProperty("name").GetString()).Should().NotContain(project);
        (await Call("search", new { query = "quokka" })).EnumerateArray().Should().BeEmpty();
        (await CallForError("get_project", new { project })).Should().Contain("not found");
        (await CallForError("create_issue", new { project, list = "Bugs", title = "Another" })).Should().Contain("not found");
        (await CallForError("create_project", new { name = project })).Should().Contain("archived");
    }

    [Fact]
    public async Task The_history_tells_changes_through_the_tools_from_the_app()
    {
        string project = await NewProject("history");
        await Call("create_issue", new { project, list = "Bugs", title = "Crash", body = "Steps" });
        await Call("update_issue", new { project, list = "Bugs", id = 1, body = "More steps" }); // right after: part of the creation

        var repository = _f.Server.Repository;
        var issue = (Organizer.Core.Model.Issue)repository.FindItem(repository.FindList(repository.FindProject(project)!, "Bugs")!, 1)!;
        issue.Status = Organizer.Core.Model.IssueStatus.Resolved;
        await repository.SaveItemAsync(issue);

        JsonElement history = await Call("get_issue_history", new { project, list = "Bugs", id = 1 });
        history.GetProperty("total").GetInt32().Should().Be(2);
        JsonElement[] versions = history.GetProperty("versions").EnumerateArray().ToArray();
        versions.Select(v => (v.GetProperty("kind").GetString(), v.GetProperty("source").GetString()))
            .Should().Equal(("edited", "app"), ("created", "mcp"));
        JsonElement change = versions[0].GetProperty("changes").EnumerateArray().Should().ContainSingle().Subject;
        (change.GetProperty("field").GetString(), change.GetProperty("from").GetString(), change.GetProperty("to").GetString())
            .Should().Be(("status", "planned", "resolved"));
        versions[0].TryGetProperty("body", out _).Should().BeFalse("bodies only come on request");

        JsonElement withBodies = await Call("get_issue_history", new { project, list = "Bugs", id = 1, includeBodies = true, limit = 1, offset = 1 });
        withBodies.GetProperty("versions").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("body").GetString().Should().Be("More steps\n", "the body as the file had it");

        await Call("create_milestone", new { project, list = "Todo", title = "Release" });
        (await Call("get_task_history", new { project, list = "Todo", id = 1 })).GetProperty("versions").EnumerateArray()
            .Should().ContainSingle().Which.GetProperty("kind").GetString().Should().Be("created");
        (await CallForError("get_task_history", new { project, list = "Bugs", id = 1 })).Should().Contain("holds issues, not tasks");
    }

    [Fact]
    public async Task Parallel_calls_that_read_and_write_one_list_all_succeed()
    {
        // Agents call tools in parallel; reads used to fail now and then with "collection was modified".
        string project = await NewProject("parallel");
        var calls = new List<Task<JsonElement>>();
        for (int i = 0; i < 40; i++)
        {
            calls.Add(Call("create_issue", new { project, list = "Bugs", title = $"Issue {i}" }));
            calls.Add(Call("list_issues", new { project, list = "Bugs" }));
            calls.Add(Call("search", new { query = "issue", project }));
        }

        await Task.WhenAll(calls);

        (await Call("list_issues", new { project, list = "Bugs" })).GetProperty("total").GetInt32().Should().Be(40);
    }
}
