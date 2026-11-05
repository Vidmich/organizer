using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Organizer.Core.Model;
using Organizer.Core.Storage;
using Organizer.Mcp.Resources;
using Organizer.Mcp.Tools;

namespace Organizer.Mcp.Tests;

/// <summary>One server and client for the whole class; every test works in its own project.</summary>
public sealed class ToolsFixture : IAsyncLifetime
{
    public McpTestHost Server { get; private set; } = null!;

    public McpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Server = await McpTestHost.StartAsync();
        Client = await Server.ConnectAsync();
    }

    public async Task DisposeAsync()
    {
        await Client.DisposeAsync();
        await Server.DisposeAsync();
    }
}

public class OrganizerToolsTests : IClassFixture<ToolsFixture>
{
    private static readonly string[] ExpectedTools =
    [
        "list_projects", "get_project", "create_project", "rename_project", "delete_project",
        "list_issue_lists", "create_issue_list", "rename_issue_list", "delete_issue_list",
        "list_task_lists", "create_task_list", "rename_task_list", "delete_task_list",
        "list_note_lists", "create_note_list", "rename_note_list", "delete_note_list",
        "list_issues", "search_issues", "get_issue", "get_issue_history", "create_issue", "update_issue", "set_issue_status", "delete_issue",
        "list_milestones", "get_milestone", "create_milestone", "update_milestone", "delete_milestone",
        "list_tasks", "get_task", "get_task_history", "create_task", "update_task", "delete_task",
        "list_note_folders", "create_note_folder", "update_note_folder", "delete_note_folder",
        "list_notes", "get_note", "create_note", "update_note", "delete_note",
        "move_item", "search",
    ];

    private readonly ToolsFixture _f;

    public OrganizerToolsTests(ToolsFixture fixture)
    {
        _f = fixture;
    }

    private McpClient Client => _f.Client;

    private Task<JsonElement> Call(string tool, object? args = null) => McpTestHost.CallAsync(Client, tool, args);

    private Task<string> CallForError(string tool, object? args = null) => McpTestHost.CallForErrorAsync(Client, tool, args);

    private static IEnumerable<string?> Titles(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString());

    /// <summary>Creates a project with one list of each type ("Bugs", "Todo", "Notes") and returns the project name.</summary>
    private async Task<string> NewProject(string suffix)
    {
        string name = $"P {suffix} {Guid.NewGuid():N}"[..24];
        await Call("create_project", new { name }); // comes with Issues, Tasks and Notes
        await Call("rename_issue_list", new { project = name, list = "Issues", newName = "Bugs" });
        await Call("rename_task_list", new { project = name, list = "Tasks", newName = "Todo" });
        return name;
    }

    // ---------------------------------------------------------------- discovery

    [Fact]
    public async Task Every_documented_tool_is_listed_with_descriptions()
    {
        IList<McpClientTool> tools = await Client.ListToolsAsync();

        tools.Select(t => t.Name).Should().BeEquivalentTo(ExpectedTools);
        foreach (McpClientTool tool in tools)
        {
            tool.Description.Should().NotBeNullOrWhiteSpace(tool.Name);
            JsonElement schema = tool.JsonSchema;
            if (schema.TryGetProperty("properties", out JsonElement properties))
            {
                foreach (JsonProperty p in properties.EnumerateObject())
                {
                    p.Value.TryGetProperty("description", out JsonElement description).Should().BeTrue($"{tool.Name}.{p.Name} needs a description");
                    description.GetString().Should().NotBeNullOrWhiteSpace($"{tool.Name}.{p.Name}");
                }
            }
        }

        McpClientTool createIssue = tools.Single(t => t.Name == "create_issue");
        createIssue.JsonSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(["project", "list", "title"]);
        tools.Single(t => t.Name == "list_projects").ProtocolTool.Annotations!.ReadOnlyHint.Should().BeTrue();
        tools.Single(t => t.Name == "delete_project").ProtocolTool.Annotations!.DestructiveHint.Should().BeTrue();
        tools.Single(t => t.Name == "set_issue_status").ProtocolTool.Annotations!.DestructiveHint.Should().BeFalse();
        McpToolCatalog.AllNames.Should().BeEquivalentTo(ExpectedTools, "the settings tree must list exactly the advertised tools");
        McpToolCatalog.AllNames.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Server_advertises_instructions_and_the_item_resource_template()
    {
        Client.ServerInstructions.Should().Contain("list_projects").And.Contain("set_issue_status");

        IList<McpClientResourceTemplate> templates = await Client.ListResourceTemplatesAsync();

        templates.Select(t => t.UriTemplate).Should().Contain(OrganizerResources.ItemUriTemplate);
    }

    // ---------------------------------------------------------------- projects

    [Fact]
    public async Task List_and_get_project_return_lists_with_counts()
    {
        string name = await NewProject("list");
        await Call("create_issue", new { project = name, list = "Bugs", title = "Open one" });
        await Call("create_issue", new { project = name, list = "Bugs", title = "Closed one", status = "closed" });

        JsonElement projects = await Call("list_projects");

        projects.ValueKind.Should().Be(JsonValueKind.Array);
        projects[0].GetProperty("name").GetString().Should().Be(Project.DefaultName);
        projects[0].GetProperty("isDefault").GetBoolean().Should().BeTrue();
        JsonElement mine = projects.EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);
        mine.GetProperty("isDefault").GetBoolean().Should().BeFalse();
        mine.GetProperty("lists").EnumerateArray().Select(l => (l.GetProperty("name").GetString(), l.GetProperty("type").GetString(), l.GetProperty("itemCount").GetInt32()))
            .Should().BeEquivalentTo([("Bugs", "issues", 2), ("Todo", "tasks", 0), ("Notes", "notes", 0)]);

        JsonElement one = await Call("get_project", new { project = name });
        one.GetProperty("path").GetString().Should().Be(_f.Server.Folder.Sub(name));
        JsonElement bugs = one.GetProperty("lists").EnumerateArray().Single(l => l.GetProperty("name").GetString() == "Bugs");
        bugs.GetProperty("openCount").GetInt32().Should().Be(1);
        one.GetProperty("lists").EnumerateArray().Single(l => l.GetProperty("name").GetString() == "Notes").TryGetProperty("openCount", out _).Should().BeFalse("notes are neither open nor done");
        (await CallForError("get_project", new { project = "Nope" })).Should().Be("Project 'Nope' not found.");
    }

    [Fact]
    public async Task Create_rename_delete_project_hit_the_disk()
    {
        string name = $"Disk {Guid.NewGuid():N}"[..16];

        JsonElement created = await Call("create_project", new { name });
        created.GetProperty("name").GetString().Should().Be(name);
        Directory.Exists(_f.Server.Folder.Sub(name)).Should().BeTrue();
        created.GetProperty("lists").EnumerateArray().Select(l => (l.GetProperty("name").GetString(), l.GetProperty("type").GetString()))
            .Should().BeEquivalentTo([("Issues", "issues"), ("Tasks", "tasks"), ("Notes", "notes")], "a new project gets one list of each kind");

        string renamed = name + " v2";
        (await Call("rename_project", new { project = name, newName = renamed })).GetProperty("name").GetString().Should().Be(renamed);
        Directory.Exists(_f.Server.Folder.Sub(renamed)).Should().BeTrue();
        Directory.Exists(_f.Server.Folder.Sub(name)).Should().BeFalse();

        (await CallForError("delete_project", new { project = renamed })).Should().Contain("confirm: true");
        Directory.Exists(_f.Server.Folder.Sub(renamed)).Should().BeTrue();

        JsonElement ok = await Call("delete_project", new { project = renamed, confirm = true });
        ok.GetProperty("ok").GetBoolean().Should().BeTrue();
        Directory.Exists(_f.Server.Folder.Sub(renamed)).Should().BeFalse();
        _f.Server.Repository.FindProject(renamed).Should().BeNull();
    }

    [Fact]
    public async Task Project_errors_carry_clear_messages()
    {
        (await CallForError("rename_project", new { project = "Nope", newName = "X" })).Should().Be("Project 'Nope' not found.");
        (await CallForError("rename_project", new { project = Project.DefaultName, newName = "X" })).Should().Contain("cannot be renamed");
        (await CallForError("delete_project", new { project = Project.DefaultName, confirm = true })).Should().Contain("cannot be deleted");
        (await CallForError("create_project", new { name = "" })).Should().Be("Parameter 'name' is required.");
        (await CallForError("create_project", new { name = "a/b" })).Should().Contain("path separators");
        (await CallForError("create_project", new { name = Project.DefaultName })).Should().Contain("already exists");
    }

    // ---------------------------------------------------------------- lists

    [Fact]
    public async Task Typed_list_tools_create_rename_delete_and_check_the_kind()
    {
        string project = await NewProject("lists");

        (await CallForError("create_issue_list", new { project, name = "bugs" })).Should().Contain("already exists");
        (await CallForError("create_note_list", new { project = "Nope", name = "X" })).Should().Be("Project 'Nope' not found.");

        JsonElement issueLists = await Call("list_issue_lists", new { project });
        issueLists.EnumerateArray().Select(l => l.GetProperty("name").GetString()).Should().Equal("Bugs");
        (await Call("list_task_lists", new { project })).EnumerateArray().Select(l => l.GetProperty("type").GetString()).Should().Equal("tasks");
        (await Call("list_note_lists", new { project })).EnumerateArray().Select(l => l.GetProperty("name").GetString()).Should().Equal("Notes");

        JsonElement renamed = await Call("rename_note_list", new { project, list = "Notes", newName = "Ideas" });
        renamed.GetProperty("name").GetString().Should().Be("Ideas");
        Directory.Exists(_f.Server.Folder.Sub(project, "Ideas")).Should().BeTrue();

        (await CallForError("rename_issue_list", new { project, list = "Ideas", newName = "X" })).Should().Be($"List '{project}/Ideas' holds notes, not issues; use the notes tools for it.");
        (await CallForError("delete_note_list", new { project, list = "Ideas", confirm = false })).Should().Contain("confirm: true");
        (await Call("delete_note_list", new { project, list = "Ideas", confirm = true })).GetProperty("ok").GetBoolean().Should().BeTrue();
        Directory.Exists(_f.Server.Folder.Sub(project, "Ideas")).Should().BeFalse();
        (await CallForError("delete_note_list", new { project, list = "Ideas", confirm = true })).Should().Be($"List 'Ideas' not found in project '{project}'.");
    }

    // ---------------------------------------------------------------- issues

    [Fact]
    public async Task Create_issue_writes_the_file_and_shows_up_in_the_repository()
    {
        string project = await NewProject("create");
        var changes = new List<ChangeKind>();
        _f.Server.Repository.Changed += (_, e) => changes.Add(e.Kind);

        JsonElement item = await Call("create_issue", new
        {
            project,
            list = "Bugs",
            title = "Crash on start",
            body = "Steps:\r\n1. open\r\n2. boom",
            status = "in-progress",
            priority = "high",
            labels = new[] { "ui", " crash " },
            tags = new[] { "v1" },
        });

        item.GetProperty("id").GetInt32().Should().Be(1);
        item.GetProperty("kind").GetString().Should().Be("issue");
        item.GetProperty("status").GetString().Should().Be("in-progress");
        item.GetProperty("priority").GetString().Should().Be("high");
        item.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).Should().Equal("ui", "crash");
        item.TryGetProperty("body", out _).Should().BeFalse("create_issue returns the summary");
        item.TryGetProperty("done", out _).Should().BeFalse("issues have no task fields");
        string path = item.GetProperty("filePath").GetString()!;
        path.Should().Be(_f.Server.Folder.Sub(project, "Bugs", "0001-crash-on-start.md"));
        File.Exists(path).Should().BeTrue();
        string file = File.ReadAllText(path);
        file.Should().StartWith("---\n").And.Contain("status: in-progress").And.Contain("priority: high").And.Contain("Steps:\n1. open\n2. boom");
        changes.Should().Contain(ChangeKind.ItemAdded);

        JsonElement full = await Call("get_issue", new { project, list = "Bugs", id = 1 });
        full.GetProperty("body").GetString().Should().Be("Steps:\n1. open\n2. boom");
        full.GetProperty("filePath").GetString().Should().Be(path);
        full.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).Should().Equal("v1");
    }

    [Fact]
    public async Task Kind_specific_tools_refuse_lists_of_another_kind()
    {
        string project = await NewProject("kinds");

        (await CallForError("create_issue", new { project, list = "Todo", title = "X" })).Should().Be($"List '{project}/Todo' holds tasks, not issues; use the tasks tools for it.");
        (await CallForError("create_task", new { project, list = "Bugs", title = "X" })).Should().Be($"List '{project}/Bugs' holds issues, not tasks; use the issues tools for it.");
        (await CallForError("list_notes", new { project, list = "Bugs" })).Should().Contain("holds issues, not notes");
        (await CallForError("create_issue", new { project, list = "Bugs", title = "X", status = "done" })).Should().Contain("not a valid status").And.Contain("open, in-progress, resolved, closed");
        (await CallForError("create_issue", new { project, list = "Bugs", title = "" })).Should().Be("Parameter 'title' is required.");
        (await CallForError("create_issue", new { project, list = "Missing", title = "X" })).Should().Be($"List 'Missing' not found in project '{project}'.");
        Directory.GetFiles(_f.Server.Folder.Sub(project, "Bugs"), "0*.md").Should().BeEmpty("nothing was created");
    }

    [Fact]
    public async Task Update_issue_changes_only_the_given_fields_and_status_has_its_own_tool()
    {
        string project = await NewProject("update");
        await Call("create_issue", new { project, list = "Bugs", title = "Old title", body = "Body", status = "open", priority = "critical", labels = new[] { "a" }, tags = new[] { "t" } });

        JsonElement updated = await Call("update_issue", new { project, list = "Bugs", id = 1, labels = Array.Empty<string>(), priority = "low" });

        updated.GetProperty("title").GetString().Should().Be("Old title");
        updated.GetProperty("status").GetString().Should().Be("open");
        updated.GetProperty("priority").GetString().Should().Be("low");
        updated.GetProperty("labels").GetArrayLength().Should().Be(0);
        updated.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).Should().Equal("t");
        (await Call("get_issue", new { project, list = "Bugs", id = 1 })).GetProperty("body").GetString().Should().Be("Body");

        JsonElement resolved = await Call("set_issue_status", new { project, list = "Bugs", id = 1, status = "resolved" });
        resolved.GetProperty("status").GetString().Should().Be("resolved");
        File.ReadAllText(resolved.GetProperty("filePath").GetString()!).Should().Contain("status: resolved");
        (await CallForError("set_issue_status", new { project, list = "Bugs", id = 1, status = "nope" })).Should().Contain("not a valid status");
        (await CallForError("update_issue", new { project, list = "Bugs", id = 1, title = "" })).Should().Be("Parameter 'title' is required.");
        (await CallForError("update_issue", new { project, list = "Bugs", id = 9 })).Should().Be($"Item #9 not found in list '{project}/Bugs'.");
    }

    [Fact]
    public async Task List_and_search_issues_filter_and_page_across_lists()
    {
        string project = await NewProject("filter");
        await Call("create_issue", new { project, list = "Bugs", title = "One", status = "open", priority = "high", labels = new[] { "ui" }, body = "the login form crashes" });
        await Call("create_issue", new { project, list = "Bugs", title = "Two", status = "closed", priority = "low", labels = new[] { "UI", "db" }, tags = new[] { "v2" } });
        await Call("create_issue", new { project, list = "Bugs", title = "Three", status = "open", priority = "low", body = "login is slow" });
        await Call("create_issue_list", new { project, name = "Ideas" });
        await Call("create_issue", new { project, list = "Ideas", title = "Four", body = "a crash of another kind" });

        JsonElement all = await Call("list_issues", new { project, list = "Bugs" });
        all.GetProperty("total").GetInt32().Should().Be(3);
        all.GetProperty("kind").GetString().Should().Be("issue");
        Titles(all).Should().Equal("One", "Two", "Three");
        all.GetProperty("items")[0].TryGetProperty("body", out _).Should().BeFalse("bodies are omitted by default");

        JsonElement everywhere = await Call("list_issues", new { project });
        everywhere.GetProperty("total").GetInt32().Should().Be(4);
        everywhere.TryGetProperty("list", out _).Should().BeFalse("the page spans every issue list");
        everywhere.GetProperty("items")[3].GetProperty("list").GetString().Should().Be("Ideas");

        JsonElement withBody = await Call("list_issues", new { project, list = "Bugs", includeBody = true, limit = 1 });
        withBody.GetProperty("items")[0].GetProperty("body").GetString().Should().Be("the login form crashes");
        withBody.GetProperty("items").GetArrayLength().Should().Be(1);
        withBody.GetProperty("total").GetInt32().Should().Be(3);

        JsonElement page = await Call("list_issues", new { project, list = "Bugs", limit = 1, offset = 1 });
        Titles(page).Should().Equal("Two");
        page.GetProperty("offset").GetInt32().Should().Be(1);

        Titles(await Call("list_issues", new { project, list = "Bugs", status = "open" })).Should().Equal("One", "Three");
        Titles(await Call("list_issues", new { project, list = "Bugs", priority = "low" })).Should().Equal("Two", "Three");
        Titles(await Call("list_issues", new { project, label = "ui" })).Should().Equal("One", "Two");
        Titles(await Call("list_issues", new { project, tag = "V2" })).Should().Equal("Two");
        Titles(await Call("list_issues", new { project, list = "Bugs", status = "open", priority = "low" })).Should().Equal("Three");
        (await CallForError("list_issues", new { project, list = "Bugs", status = "weird" })).Should().Contain("not a valid status");

        Titles(await Call("search_issues", new { project, text = "login" })).Should().Equal("One", "Three");
        Titles(await Call("search_issues", new { project, text = "crash" })).Should().Equal("One", "Four");
        Titles(await Call("search_issues", new { project, list = "Bugs", text = "crash" })).Should().Equal("One");
        Titles(await Call("search_issues", new { project, body = "crash", status = "open" })).Should().Equal("One");
        Titles(await Call("search_issues", new { project, body = "crash", status = "planned" })).Should().Equal(["Four"], "an issue created without a status is planned");
        Titles(await Call("search_issues", new { project, title = "t" })).Should().Equal("Two", "Three");
        Titles(await Call("search_issues", new { project, text = "login", label = "ui" })).Should().Equal("One");
        Titles(await Call("search_issues", new { project, text = "#2" })).Should().Equal("Two");
        (await Call("search_issues", new { project, text = "nothing-like-this" })).GetProperty("total").GetInt32().Should().Be(0);
    }

    // ---------------------------------------------------------------- milestones & tasks

    [Fact]
    public async Task Milestone_filter_resolves_each_task_list_on_its_own()
    {
        // Milestone #1 exists in both lists; each task belongs to the #1 of its own list.
        string project = await NewProject("ms2");
        await Call("create_task_list", new { project, name = "Later" });
        await Call("create_milestone", new { project, list = "Todo", title = "Todo release" });
        await Call("create_milestone", new { project, list = "Later", title = "Later release" });
        await Call("create_task", new { project, list = "Todo", title = "Todo task", milestone = 1 });
        await Call("create_task", new { project, list = "Later", title = "Later task", milestone = 1 });
        await Call("create_task", new { project, list = "Later", title = "Later loose" });

        Titles(await Call("list_tasks", new { project, milestone = 1 })).Should().BeEquivalentTo("Todo task", "Later task");
        Titles(await Call("list_tasks", new { project, milestone = 0 })).Should().Equal("Later loose");
        Titles(await Call("list_tasks", new { project, list = "Later", milestone = 1 })).Should().Equal("Later task");
        JsonElement milestones = await Call("list_milestones", new { project });
        milestones.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("taskCount").GetInt32()).Should().Equal(1, 1);
    }

    [Fact]
    public async Task Milestones_group_tasks()
    {
        string project = await NewProject("ms");
        JsonElement milestone = await Call("create_milestone", new { project, list = "Todo", title = "Release", due = "2026-12-01" });
        milestone.GetProperty("kind").GetString().Should().Be("milestone");
        milestone.GetProperty("isMilestone").GetBoolean().Should().BeTrue();
        milestone.GetProperty("taskCount").GetInt32().Should().Be(0);

        JsonElement task = await Call("create_task", new { project, list = "Todo", title = "Write notes", due = "2026-10-01", milestone = 1, done = true, priority = "low", tags = new[] { "docs" } });
        task.GetProperty("id").GetInt32().Should().Be(2);
        task.GetProperty("kind").GetString().Should().Be("task");
        task.GetProperty("due").GetString().Should().Be("2026-10-01");
        task.GetProperty("parent").GetInt32().Should().Be(1);
        task.GetProperty("done").GetBoolean().Should().BeTrue();
        task.GetProperty("priority").GetString().Should().Be("low");
        task.TryGetProperty("status", out _).Should().BeFalse();
        await Call("create_task", new { project, list = "Todo", title = "Loose" });
        await Call("create_task", new { project, list = "Todo", title = "Also scheduled", milestone = 1 });

        JsonElement got = await Call("get_milestone", new { project, list = "Todo", id = 1 });
        got.GetProperty("taskCount").GetInt32().Should().Be(2);
        got.GetProperty("doneTaskCount").GetInt32().Should().Be(1);
        Titles(await Call("list_milestones", new { project })).Should().Equal("Release");
        Titles(await Call("list_tasks", new { project, list = "Todo" })).Should().Equal("Write notes", "Loose", "Also scheduled");
        Titles(await Call("list_tasks", new { project, milestone = 1 })).Should().Equal("Write notes", "Also scheduled");
        Titles(await Call("list_tasks", new { project, milestone = 0 })).Should().Equal("Loose");
        Titles(await Call("list_tasks", new { project, done = false })).Should().Equal("Loose", "Also scheduled");
        Titles(await Call("list_tasks", new { project, tag = "docs" })).Should().Equal("Write notes");

        (await CallForError("get_task", new { project, list = "Todo", id = 1 })).Should().Be($"#1 in '{project}/Todo' is a milestone, not a task; use the *_milestone tools for it.");
        (await CallForError("get_milestone", new { project, list = "Todo", id = 2 })).Should().Be($"#2 in '{project}/Todo' is a task, not a milestone; use the *_task tools for it.");
        (await CallForError("create_task", new { project, list = "Todo", title = "X", due = "next week" })).Should().Contain("yyyy-MM-dd");
        (await CallForError("create_task", new { project, list = "Todo", title = "X", milestone = 99 })).Should().Be($"Milestone #99 not found in list '{project}/Todo'.");
        (await CallForError("create_task", new { project, list = "Todo", title = "X", milestone = 3 })).Should().Be($"#3 in '{project}/Todo' is not a milestone.");

        JsonElement cleared = await Call("update_task", new { project, list = "Todo", id = 2, due = "", milestone = 0, done = false });
        cleared.TryGetProperty("due", out _).Should().BeFalse();
        cleared.TryGetProperty("parent", out _).Should().BeFalse();
        cleared.GetProperty("done").GetBoolean().Should().BeFalse();
        (await CallForError("update_milestone", new { project, list = "Todo", id = 1, done = true }))
            .Should().Be("Milestone #1 has tasks; it is done when all of them are done. Mark its tasks instead (update_task done).");
        JsonElement renamed = await Call("update_milestone", new { project, list = "Todo", id = 1, title = "Release 1.0" });
        renamed.GetProperty("title").GetString().Should().Be("Release 1.0");
        renamed.GetProperty("done").GetBoolean().Should().BeFalse("task #4 is open");
        Titles(await Call("list_milestones", new { project, done = true })).Should().BeEmpty();
        await Call("update_task", new { project, list = "Todo", id = 4, done = true });
        (await Call("get_milestone", new { project, list = "Todo", id = 1 })).GetProperty("done").GetBoolean().Should().BeTrue("all of its tasks are done");
        Titles(await Call("list_milestones", new { project, done = true })).Should().Equal("Release 1.0");

        (await Call("delete_milestone", new { project, list = "Todo", id = 1 })).GetProperty("ok").GetBoolean().Should().BeTrue();
        (await Call("get_task", new { project, list = "Todo", id = 4 })).TryGetProperty("parent", out _).Should().BeFalse("its milestone is gone");
        (await Call("delete_task", new { project, list = "Todo", id = 4 })).GetProperty("ok").GetBoolean().Should().BeTrue();
        (await CallForError("delete_task", new { project, list = "Todo", id = 4 })).Should().Be($"Item #4 not found in list '{project}/Todo'.");
    }

    // ---------------------------------------------------------------- notes

    [Fact]
    public async Task Notes_live_in_folders_like_files()
    {
        string project = await NewProject("folders");
        JsonElement recipes = await Call("create_note_folder", new { project, list = "Notes", path = "Recipes", description = "Things to cook" });
        recipes.GetProperty("path").GetString().Should().Be("Recipes");
        recipes.GetProperty("name").GetString().Should().Be("Recipes");
        recipes.TryGetProperty("parent", out _).Should().BeFalse();
        recipes.GetProperty("description").GetString().Should().Be("Things to cook");
        JsonElement sweet = await Call("create_note_folder", new { project, list = "Notes", path = "Recipes/Sweet" });
        sweet.GetProperty("parent").GetString().Should().Be("Recipes");
        string projectPath = (await Call("get_project", new { project })).GetProperty("path").GetString()!;
        Directory.Exists(Path.Combine(projectPath, "Notes", "Recipes", "Sweet")).Should().BeTrue();

        JsonElement pancakes = await Call("create_note", new { project, list = "Notes", title = "Pancakes", folder = "Recipes/Sweet" });
        pancakes.GetProperty("kind").GetString().Should().Be("note");
        pancakes.GetProperty("folder").GetString().Should().Be("Recipes/Sweet");
        pancakes.GetProperty("filePath").GetString().Should().EndWith(Path.Combine("Recipes", "Sweet", "0001-pancakes.md"));
        pancakes.TryGetProperty("parent", out _).Should().BeFalse();
        await Call("create_note", new { project, list = "Notes", title = "Soup", folder = "Recipes" });
        await Call("create_note", new { project, list = "Notes", title = "Loose", tags = new[] { "misc" } });
        await Call("create_note", new { project, list = "Notes", title = "Top", folder = "/" });

        Titles(await Call("list_notes", new { project, list = "Notes" })).Should().Equal("Loose", "Top", "Soup", "Pancakes");
        Titles(await Call("list_notes", new { project, folder = "/" })).Should().Equal("Loose", "Top");
        Titles(await Call("list_notes", new { project, folder = "Recipes" })).Should().Equal("Soup");
        Titles(await Call("list_notes", new { project, folder = "recipes", recursive = true })).Should().Equal("Soup", "Pancakes");
        Titles(await Call("list_notes", new { project, tag = "misc" })).Should().Equal("Loose");
        (await CallForError("list_notes", new { project, folder = "Nope" })).Should().Be($"Folder 'Nope' not found in list '{project}/Notes'.");

        JsonElement folders = await Call("list_note_folders", new { project, list = "Notes" });
        folders.EnumerateArray().Select(f => f.GetProperty("path").GetString()).Should().Equal("Recipes", "Recipes/Sweet");
        folders[0].GetProperty("noteCount").GetInt32().Should().Be(1);
        folders[0].GetProperty("folderCount").GetInt32().Should().Be(1);

        // Moving a note between folders moves its file.
        JsonElement moved = await Call("update_note", new { project, list = "Notes", id = 1, folder = "/" });
        moved.TryGetProperty("folder", out _).Should().BeFalse();
        moved.GetProperty("filePath").GetString().Should().EndWith(Path.Combine("Notes", "0001-pancakes.md"));
        (await Call("get_note", new { project, list = "Notes", id = 2 })).GetProperty("folder").GetString().Should().Be("Recipes");

        // Renaming / moving a folder takes its contents along.
        JsonElement renamed = await Call("update_note_folder", new { project, list = "Notes", path = "Recipes/Sweet", newName = "Desserts", moveTo = "/", description = "Sweet things" });
        renamed.GetProperty("path").GetString().Should().Be("Desserts");
        renamed.GetProperty("description").GetString().Should().Be("Sweet things");
        (await CallForError("update_note_folder", new { project, list = "Notes", path = "Recipes", moveTo = "Recipes" })).Should().Be("Cannot move folder 'Recipes' into itself.");
        (await CallForError("create_note_folder", new { project, list = "Notes", path = "Recipes" })).Should().Contain("already exists");
        (await CallForError("create_note_folder", new { project, list = "Bugs", path = "X" })).Should().Contain("holds issues");

        (await CallForError("delete_note_folder", new { project, list = "Notes", path = "Recipes" })).Should().Contain("confirm: true");
        (await Call("delete_note_folder", new { project, list = "Notes", path = "Recipes", confirm = true })).GetProperty("ok").GetBoolean().Should().BeTrue();
        Titles(await Call("list_notes", new { project, list = "Notes" })).Should().Equal("Pancakes", "Loose", "Top");
        Directory.Exists(Path.Combine(projectPath, "Notes", "Recipes")).Should().BeFalse();

        JsonElement item = await Call("create_note", new { project, list = "Notes", title = "Gone soon" });
        string path = item.GetProperty("filePath").GetString()!;
        (await Call("delete_note", new { project, list = "Notes", id = 5 })).GetProperty("ok").GetBoolean().Should().BeTrue();
        File.Exists(path).Should().BeFalse();
        (await CallForError("delete_note", new { project, list = "Notes", id = 5 })).Should().Be($"Item #5 not found in list '{project}/Notes'.");
    }

    // ---------------------------------------------------------------- across kinds

    [Fact]
    public async Task Move_item_assigns_a_new_id_and_converts_the_type()
    {
        string source = await NewProject("move-src");
        string target = await NewProject("move-dst");
        await Call("create_task", new { project = source, list = "Todo", title = "Filler" });
        await Call("create_issue", new { project = target, list = "Bugs", title = "Existing bug" });
        JsonElement task = await Call("create_task", new { project = source, list = "Todo", title = "Becomes a bug", body = "why", priority = "high", due = "2026-05-05" });
        string oldPath = task.GetProperty("filePath").GetString()!;

        JsonElement moved = await Call("move_item", new { project = source, list = "Todo", id = 2, targetProject = target, targetList = "Bugs" });

        moved.GetProperty("id").GetInt32().Should().Be(2, "the target list already had one item");
        moved.GetProperty("project").GetString().Should().Be(target);
        moved.GetProperty("list").GetString().Should().Be("Bugs");
        moved.GetProperty("kind").GetString().Should().Be("issue");
        moved.GetProperty("priority").GetString().Should().Be("high");
        moved.GetProperty("status").GetString().Should().Be("open");
        moved.TryGetProperty("due", out _).Should().BeFalse("issues have no due date");
        File.Exists(oldPath).Should().BeFalse();
        File.Exists(moved.GetProperty("filePath").GetString()!).Should().BeTrue();
        (await Call("get_issue", new { project = target, list = "Bugs", id = 2 })).GetProperty("body").GetString().Should().Be("why");
        (await CallForError("get_task", new { project = source, list = "Todo", id = 2 })).Should().Contain("not found");
        (await CallForError("move_item", new { project = target, list = "Bugs", id = 2, targetProject = target, targetList = "Bugs" })).Should().Contain("already in list");
    }

    [Fact]
    public async Task Search_finds_body_text_across_projects_and_respects_filters()
    {
        string a = await NewProject("search-a");
        string b = await NewProject("search-b");
        string needle = $"zebra{Guid.NewGuid():N}"[..14];
        await Call("create_note", new { project = a, list = "Notes", title = "Plain note", body = $"Something about the {needle} in the wild, and more text after it." });
        await Call("create_issue", new { project = b, list = "Bugs", title = $"{needle} crash", labels = new[] { "ui" } });
        await Call("create_task", new { project = b, list = "Todo", title = "Unrelated", tags = new[] { needle } });

        JsonElement hits = await Call("search", new { query = needle });

        hits.EnumerateArray().Select(h => (h.GetProperty("project").GetString(), h.GetProperty("list").GetString()))
            .Should().Equal((b, "Bugs"), (b, "Todo"), (a, "Notes"));
        hits.EnumerateArray().Select(h => h.GetProperty("kind").GetString()).Should().Equal("issue", "task", "note");
        hits[0].GetProperty("score").GetDouble().Should().BeGreaterThan(hits[2].GetProperty("score").GetDouble());
        hits.EnumerateArray().Select(h => h.GetProperty("field").GetString()).Should().Equal("title", "label", "body");
        hits[2].GetProperty("snippet").GetString().Should().Contain(needle).And.NotBe("Plain note");
        hits[0].GetProperty("snippet").GetString().Should().BeEmpty("the issue has no body");

        (await Call("search", new { query = needle, project = a })).GetArrayLength().Should().Be(1);
        (await Call("search", new { query = needle, type = "issues" })).EnumerateArray().Single().GetProperty("list").GetString().Should().Be("Bugs");
        (await Call("search", new { query = $"{needle} crash" })).GetArrayLength().Should().Be(1, "every term must match");
        (await Call("search", new { query = needle, limit = 2 })).GetArrayLength().Should().Be(2);
        (await Call("search", new { query = "#1 " + needle, project = a })).GetArrayLength().Should().Be(1);
        (await Call("search", new { query = "#2 " + needle, project = a })).GetArrayLength().Should().Be(0);
        (await Call("search", new { query = $"project:\"{a}\" {needle}" })).GetArrayLength().Should().Be(1, "filters in the query text work too");
        (await Call("search", new { query = $"type:issues label:ui {needle}" })).EnumerateArray().Single().GetProperty("id").GetInt32().Should().Be(hits[0].GetProperty("id").GetInt32());
        (await Call("search", new { query = $"is:open {needle}" })).GetArrayLength().Should().Be(2, "notes are neither open nor done");
        (await CallForError("search", new { query = "   " })).Should().Be("Parameter 'query' is required.");
        (await CallForError("search", new { query = "project:nope x" })).Should().Be("Project 'nope' not found.");
    }

    // ---------------------------------------------------------------- resources

    [Fact]
    public async Task Item_resource_returns_the_markdown_file()
    {
        string project = await NewProject("resource");
        JsonElement item = await Call("create_note", new { project, list = "Notes", title = "Read me", body = "Hello **world**" });
        string expected = File.ReadAllText(item.GetProperty("filePath").GetString()!);
        string uri = $"organizer://{Uri.EscapeDataString(project)}/Notes/1";

        ReadResourceResult result = await Client.ReadResourceAsync(uri);

        TextResourceContents text = result.Contents.Should().ContainSingle().Which.Should().BeOfType<TextResourceContents>().Which;
        text.MimeType.Should().Be("text/markdown");
        text.Text.Should().Be(expected);
        text.Uri.Should().Be(uri);
    }
}
