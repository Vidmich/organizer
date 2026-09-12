using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Organizer.Core.Model;
using Organizer.Core.Storage;
using Organizer.Mcp.Resources;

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
        "list_projects", "create_project", "rename_project", "delete_project",
        "create_list", "rename_list", "delete_list",
        "list_items", "get_item", "create_item", "update_item", "delete_item", "move_item",
        "search",
    ];

    private readonly ToolsFixture _f;

    public OrganizerToolsTests(ToolsFixture fixture)
    {
        _f = fixture;
    }

    private McpClient Client => _f.Client;

    private Task<JsonElement> Call(string tool, object? args = null) => McpTestHost.CallAsync(Client, tool, args);

    private Task<string> CallForError(string tool, object? args = null) => McpTestHost.CallForErrorAsync(Client, tool, args);

    /// <summary>Creates a project with one list of each type and returns the project name.</summary>
    private async Task<string> NewProject(string suffix)
    {
        string name = $"P {suffix} {Guid.NewGuid():N}"[..24];
        await Call("create_project", new { name });
        await Call("create_list", new { project = name, name = "Bugs", type = "issues" });
        await Call("create_list", new { project = name, name = "Todo", type = "tasks" });
        await Call("create_list", new { project = name, name = "Notes", type = "notes" });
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

        McpClientTool createItem = tools.Single(t => t.Name == "create_item");
        createItem.JsonSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(["project", "list", "title"]);
        McpClientTool listProjects = tools.Single(t => t.Name == "list_projects");
        listProjects.ProtocolTool.Annotations!.ReadOnlyHint.Should().BeTrue();
        tools.Single(t => t.Name == "delete_project").ProtocolTool.Annotations!.DestructiveHint.Should().BeTrue();
    }

    [Fact]
    public async Task Server_advertises_instructions_and_the_item_resource_template()
    {
        Client.ServerInstructions.Should().Contain("list_projects");

        IList<McpClientResourceTemplate> templates = await Client.ListResourceTemplatesAsync();

        templates.Select(t => t.UriTemplate).Should().Contain(OrganizerResources.ItemUriTemplate);
    }

    // ---------------------------------------------------------------- projects

    [Fact]
    public async Task List_projects_returns_default_first_with_lists()
    {
        string name = await NewProject("list");

        JsonElement projects = await Call("list_projects");

        projects.ValueKind.Should().Be(JsonValueKind.Array);
        projects[0].GetProperty("name").GetString().Should().Be(Project.DefaultName);
        projects[0].GetProperty("isDefault").GetBoolean().Should().BeTrue();
        JsonElement mine = projects.EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);
        mine.GetProperty("isDefault").GetBoolean().Should().BeFalse();
        mine.GetProperty("lists").EnumerateArray().Select(l => (l.GetProperty("name").GetString(), l.GetProperty("type").GetString(), l.GetProperty("itemCount").GetInt32()))
            .Should().BeEquivalentTo([("Bugs", "issues", 0), ("Todo", "tasks", 0), ("Notes", "notes", 0)]);
    }

    [Fact]
    public async Task Create_rename_delete_project_hit_the_disk()
    {
        string name = $"Disk {Guid.NewGuid():N}"[..16];

        JsonElement created = await Call("create_project", new { name });
        created.GetProperty("name").GetString().Should().Be(name);
        Directory.Exists(_f.Server.Folder.Sub(name)).Should().BeTrue();

        string renamed = name + " v2";
        (await Call("rename_project", new { name, newName = renamed })).GetProperty("name").GetString().Should().Be(renamed);
        Directory.Exists(_f.Server.Folder.Sub(renamed)).Should().BeTrue();
        Directory.Exists(_f.Server.Folder.Sub(name)).Should().BeFalse();

        (await CallForError("delete_project", new { name = renamed })).Should().Contain("confirm: true");
        Directory.Exists(_f.Server.Folder.Sub(renamed)).Should().BeTrue();

        JsonElement ok = await Call("delete_project", new { name = renamed, confirm = true });
        ok.GetProperty("ok").GetBoolean().Should().BeTrue();
        Directory.Exists(_f.Server.Folder.Sub(renamed)).Should().BeFalse();
        _f.Server.Repository.FindProject(renamed).Should().BeNull();
    }

    [Fact]
    public async Task Project_errors_carry_clear_messages()
    {
        (await CallForError("rename_project", new { name = "Nope", newName = "X" })).Should().Be("Project 'Nope' not found.");
        (await CallForError("rename_project", new { name = Project.DefaultName, newName = "X" })).Should().Contain("cannot be renamed");
        (await CallForError("delete_project", new { name = Project.DefaultName, confirm = true })).Should().Contain("cannot be deleted");
        (await CallForError("create_project", new { name = "" })).Should().Be("Parameter 'name' is required.");
        (await CallForError("create_project", new { name = "a/b" })).Should().Contain("path separators");
        (await CallForError("create_project", new { name = Project.DefaultName })).Should().Contain("already exists");
    }

    // ---------------------------------------------------------------- lists

    [Fact]
    public async Task Create_list_validates_type_and_duplicates()
    {
        string project = await NewProject("lists");

        (await CallForError("create_list", new { project, name = "X", type = "things" })).Should().Contain("not a valid type").And.Contain("issues, tasks, notes");
        (await CallForError("create_list", new { project, name = "bugs", type = "issues" })).Should().Contain("already exists");
        (await CallForError("create_list", new { project = "Nope", name = "X", type = "notes" })).Should().Be("Project 'Nope' not found.");

        JsonElement renamed = await Call("rename_list", new { project, name = "Notes", newName = "Ideas" });
        renamed.GetProperty("name").GetString().Should().Be("Ideas");
        Directory.Exists(_f.Server.Folder.Sub(project, "Ideas")).Should().BeTrue();

        (await CallForError("delete_list", new { project, name = "Ideas", confirm = false })).Should().Contain("confirm: true");
        (await Call("delete_list", new { project, name = "Ideas", confirm = true })).GetProperty("ok").GetBoolean().Should().BeTrue();
        Directory.Exists(_f.Server.Folder.Sub(project, "Ideas")).Should().BeFalse();
        (await CallForError("delete_list", new { project, name = "Ideas", confirm = true })).Should().Be($"List 'Ideas' not found in project '{project}'.");
    }

    // ---------------------------------------------------------------- items

    [Fact]
    public async Task Create_item_writes_the_file_and_shows_up_in_the_repository()
    {
        string project = await NewProject("create");
        var changes = new List<ChangeKind>();
        _f.Server.Repository.Changed += (_, e) => changes.Add(e.Kind);

        JsonElement item = await Call("create_item", new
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
        item.GetProperty("type").GetString().Should().Be("issues");
        item.GetProperty("status").GetString().Should().Be("in-progress");
        item.GetProperty("priority").GetString().Should().Be("high");
        item.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).Should().Equal("ui", "crash");
        item.TryGetProperty("body", out _).Should().BeFalse("create_item returns the summary");
        item.TryGetProperty("done", out _).Should().BeFalse("issues have no task fields");
        string path = item.GetProperty("filePath").GetString()!;
        path.Should().Be(_f.Server.Folder.Sub(project, "Bugs", "0001-crash-on-start.md"));
        File.Exists(path).Should().BeTrue();
        string file = File.ReadAllText(path);
        file.Should().StartWith("---\n").And.Contain("status: in-progress").And.Contain("priority: high").And.Contain("Steps:\n1. open\n2. boom");
        changes.Should().Contain(ChangeKind.ItemAdded);

        JsonElement full = await Call("get_item", new { project, list = "Bugs", id = 1 });
        full.GetProperty("body").GetString().Should().Be("Steps:\n1. open\n2. boom");
        full.GetProperty("filePath").GetString().Should().Be(path);
        full.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).Should().Equal("v1");
    }

    [Fact]
    public async Task Create_task_with_due_parent_and_milestone()
    {
        string project = await NewProject("task");
        JsonElement milestone = await Call("create_item", new { project, list = "Todo", title = "Release", isMilestone = true });
        milestone.GetProperty("isMilestone").GetBoolean().Should().BeTrue();

        JsonElement task = await Call("create_item", new { project, list = "Todo", title = "Write notes", due = "2026-10-01", parent = 1, done = true, priority = "low" });

        task.GetProperty("id").GetInt32().Should().Be(2);
        task.GetProperty("due").GetString().Should().Be("2026-10-01");
        task.GetProperty("parent").GetInt32().Should().Be(1);
        task.GetProperty("done").GetBoolean().Should().BeTrue();
        task.GetProperty("priority").GetString().Should().Be("low");
        task.TryGetProperty("status", out _).Should().BeFalse();

        (await CallForError("create_item", new { project, list = "Todo", title = "X", due = "next week" })).Should().Contain("yyyy-MM-dd");
        (await CallForError("create_item", new { project, list = "Todo", title = "X", parent = 99 })).Should().Be($"Parent #99 not found in list '{project}/Todo'.");
    }

    [Fact]
    public async Task Type_specific_fields_are_rejected_on_the_wrong_list_type()
    {
        string project = await NewProject("types");

        (await CallForError("create_item", new { project, list = "Todo", title = "X", status = "open" })).Should().Be($"Field 'status' applies to issues only; list '{project}/Todo' has type tasks.");
        (await CallForError("create_item", new { project, list = "Bugs", title = "X", done = true })).Should().Be($"Field 'done' applies to tasks only; list '{project}/Bugs' has type issues.");
        (await CallForError("create_item", new { project, list = "Notes", title = "X", priority = "high" })).Should().Contain("applies to issues and tasks only");
        (await CallForError("create_item", new { project, list = "Bugs", title = "X", status = "done" })).Should().Contain("not a valid status").And.Contain("open, in-progress, resolved, closed");
        (await CallForError("create_item", new { project, list = "Bugs", title = "" })).Should().Be("Parameter 'title' is required.");
        (await CallForError("create_item", new { project, list = "Missing", title = "X" })).Should().Be($"List 'Missing' not found in project '{project}'.");
        Directory.GetFiles(_f.Server.Folder.Sub(project, "Bugs"), "0*.md").Should().BeEmpty("nothing was created");
    }

    [Fact]
    public async Task Update_item_changes_only_the_given_fields()
    {
        string project = await NewProject("update");
        await Call("create_item", new { project, list = "Bugs", title = "Old title", body = "Body", status = "open", priority = "critical", labels = new[] { "a" }, tags = new[] { "t" } });

        JsonElement updated = await Call("update_item", new { project, list = "Bugs", id = 1, patch = new { status = "resolved", labels = Array.Empty<string>() } });

        updated.GetProperty("title").GetString().Should().Be("Old title");
        updated.GetProperty("status").GetString().Should().Be("resolved");
        updated.GetProperty("priority").GetString().Should().Be("critical");
        updated.GetProperty("labels").GetArrayLength().Should().Be(0);
        updated.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).Should().Equal("t");
        JsonElement full = await Call("get_item", new { project, list = "Bugs", id = 1 });
        full.GetProperty("body").GetString().Should().Be("Body");
        File.ReadAllText(full.GetProperty("filePath").GetString()!).Should().Contain("status: resolved");

        JsonElement retitled = await Call("update_item", new { project, list = "Bugs", id = 1, patch = new { title = "New title", body = "New body" } });
        retitled.GetProperty("filePath").GetString().Should().EndWith("0001-new-title.md");
        File.Exists(_f.Server.Folder.Sub(project, "Bugs", "0001-old-title.md")).Should().BeFalse();

        (await CallForError("update_item", new { project, list = "Bugs", id = 1, patch = new { done = true } })).Should().Contain("applies to tasks only");
        (await CallForError("update_item", new { project, list = "Bugs", id = 7, patch = new { title = "x" } })).Should().Be($"Item #7 not found in list '{project}/Bugs'.");
        (await CallForError("update_item", new { project, list = "Bugs", id = 1, patch = new { title = "" } })).Should().Be("Parameter 'title' is required.");
    }

    [Fact]
    public async Task Notes_nest_under_notes()
    {
        string project = await NewProject("nest");
        await Call("create_item", new { project, list = "Notes", title = "Recipes" });
        JsonElement child = await Call("create_item", new { project, list = "Notes", title = "Pancakes", parent = 1 });
        child.GetProperty("parent").GetInt32().Should().Be(1);
        child.TryGetProperty("isMilestone", out _).Should().BeFalse();

        JsonElement grandChild = await Call("create_item", new { project, list = "Notes", title = "Vegan", parent = 2 });
        grandChild.GetProperty("parent").GetInt32().Should().Be(2);

        (await CallForError("update_item", new { project, list = "Notes", id = 1, patch = new { parent = 3 } })).Should().Be("A note cannot be moved under one of its own sub-notes.");
        (await CallForError("update_item", new { project, list = "Notes", id = 1, patch = new { parent = 1 } })).Should().Be("A note cannot be its own parent.");
        (await CallForError("create_item", new { project, list = "Notes", title = "X", parent = 99 })).Should().Be($"Parent #99 not found in list '{project}/Notes'.");
        (await CallForError("create_item", new { project, list = "Bugs", title = "X", parent = 1 })).Should().Contain("applies to tasks and notes only");

        JsonElement top = await Call("update_item", new { project, list = "Notes", id = 3, patch = new { parent = 0 } });
        top.TryGetProperty("parent", out _).Should().BeFalse();
        (await Call("get_item", new { project, list = "Notes", id = 2 })).GetProperty("parent").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Update_task_clears_due_and_parent()
    {
        string project = await NewProject("clear");
        await Call("create_item", new { project, list = "Todo", title = "Milestone", isMilestone = true });
        await Call("create_item", new { project, list = "Todo", title = "Task", due = "2026-01-02", parent = 1 });

        JsonElement cleared = await Call("update_item", new { project, list = "Todo", id = 2, patch = new { due = "", parent = 0, done = true } });

        cleared.TryGetProperty("due", out _).Should().BeFalse();
        cleared.TryGetProperty("parent", out _).Should().BeFalse();
        cleared.GetProperty("done").GetBoolean().Should().BeTrue();
        (await CallForError("update_item", new { project, list = "Todo", id = 2, patch = new { parent = 2 } })).Should().Be("A task cannot be its own parent.");
    }

    [Fact]
    public async Task Delete_item_removes_the_file()
    {
        string project = await NewProject("delete");
        JsonElement item = await Call("create_item", new { project, list = "Notes", title = "Gone soon" });
        string path = item.GetProperty("filePath").GetString()!;

        JsonElement ok = await Call("delete_item", new { project, list = "Notes", id = 1 });

        ok.GetProperty("ok").GetBoolean().Should().BeTrue();
        File.Exists(path).Should().BeFalse();
        (await CallForError("delete_item", new { project, list = "Notes", id = 1 })).Should().Be($"Item #1 not found in list '{project}/Notes'.");
    }

    [Fact]
    public async Task Move_item_assigns_a_new_id_and_converts_the_type()
    {
        string source = await NewProject("move-src");
        string target = await NewProject("move-dst");
        await Call("create_item", new { project = source, list = "Todo", title = "Filler" });
        await Call("create_item", new { project = target, list = "Bugs", title = "Existing bug" });
        JsonElement task = await Call("create_item", new { project = source, list = "Todo", title = "Becomes a bug", body = "why", priority = "high", due = "2026-05-05" });
        string oldPath = task.GetProperty("filePath").GetString()!;

        JsonElement moved = await Call("move_item", new { project = source, list = "Todo", id = 2, targetProject = target, targetList = "Bugs" });

        moved.GetProperty("id").GetInt32().Should().Be(2, "the target list already had one item");
        moved.GetProperty("project").GetString().Should().Be(target);
        moved.GetProperty("list").GetString().Should().Be("Bugs");
        moved.GetProperty("type").GetString().Should().Be("issues");
        moved.GetProperty("priority").GetString().Should().Be("high");
        moved.GetProperty("status").GetString().Should().Be("open");
        moved.TryGetProperty("due", out _).Should().BeFalse("issues have no due date");
        File.Exists(oldPath).Should().BeFalse();
        File.Exists(moved.GetProperty("filePath").GetString()!).Should().BeTrue();
        (await Call("get_item", new { project = target, list = "Bugs", id = 2 })).GetProperty("body").GetString().Should().Be("why");
        (await CallForError("get_item", new { project = source, list = "Todo", id = 2 })).Should().Contain("not found");
        (await CallForError("move_item", new { project = target, list = "Bugs", id = 2, targetProject = target, targetList = "Bugs" })).Should().Contain("already in list");
    }

    [Fact]
    public async Task List_items_filters_and_pages()
    {
        string project = await NewProject("filter");
        await Call("create_item", new { project, list = "Bugs", title = "One", status = "open", priority = "high", labels = new[] { "ui" }, body = "b1" });
        await Call("create_item", new { project, list = "Bugs", title = "Two", status = "closed", priority = "low", labels = new[] { "UI", "db" } });
        await Call("create_item", new { project, list = "Bugs", title = "Three", status = "open", priority = "low" });

        JsonElement all = await Call("list_items", new { project, list = "Bugs" });
        all.GetProperty("total").GetInt32().Should().Be(3);
        all.GetProperty("type").GetString().Should().Be("issues");
        all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).Should().Equal("One", "Two", "Three");
        all.GetProperty("items")[0].TryGetProperty("body", out _).Should().BeFalse("bodies are omitted by default");

        JsonElement withBody = await Call("list_items", new { project, list = "Bugs", includeBody = true, limit = 1 });
        withBody.GetProperty("items")[0].GetProperty("body").GetString().Should().Be("b1");
        withBody.GetProperty("items").GetArrayLength().Should().Be(1);
        withBody.GetProperty("total").GetInt32().Should().Be(3);

        JsonElement page = await Call("list_items", new { project, list = "Bugs", limit = 1, offset = 1 });
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).Should().Equal("Two");
        page.GetProperty("offset").GetInt32().Should().Be(1);

        Titles(await Call("list_items", new { project, list = "Bugs", status = "open" })).Should().Equal("One", "Three");
        Titles(await Call("list_items", new { project, list = "Bugs", priority = "low" })).Should().Equal("Two", "Three");
        Titles(await Call("list_items", new { project, list = "Bugs", label = "ui" })).Should().Equal("One", "Two");
        Titles(await Call("list_items", new { project, list = "Bugs", status = "open", priority = "low" })).Should().Equal("Three");

        await Call("create_item", new { project, list = "Todo", title = "Done", done = true });
        await Call("create_item", new { project, list = "Todo", title = "Open" });
        Titles(await Call("list_items", new { project, list = "Todo", done = true })).Should().Equal("Done");
        Titles(await Call("list_items", new { project, list = "Todo", done = false })).Should().Equal("Open");

        (await CallForError("list_items", new { project, list = "Todo", status = "open" })).Should().Contain("applies to issues only");
        (await CallForError("list_items", new { project, list = "Bugs", done = true })).Should().Contain("applies to tasks only");
        (await CallForError("list_items", new { project, list = "Notes", priority = "low" })).Should().Contain("does not apply to notes");
        (await CallForError("list_items", new { project, list = "Bugs", status = "weird" })).Should().Contain("not a valid status");

        static IEnumerable<string?> Titles(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString());
    }

    // ---------------------------------------------------------------- search

    [Fact]
    public async Task Search_finds_body_text_across_projects_and_respects_filters()
    {
        string a = await NewProject("search-a");
        string b = await NewProject("search-b");
        string needle = $"zebra{Guid.NewGuid():N}"[..14];
        await Call("create_item", new { project = a, list = "Notes", title = "Plain note", body = $"Something about the {needle} in the wild, and more text after it." });
        await Call("create_item", new { project = b, list = "Bugs", title = $"{needle} crash", labels = new[] { "ui" } });
        await Call("create_item", new { project = b, list = "Todo", title = "Unrelated", tags = new[] { needle } });

        JsonElement hits = await Call("search", new { query = needle });

        hits.EnumerateArray().Select(h => (h.GetProperty("project").GetString(), h.GetProperty("list").GetString()))
            .Should().Equal((b, "Bugs"), (b, "Todo"), (a, "Notes"));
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
        JsonElement item = await Call("create_item", new { project, list = "Notes", title = "Read me", body = "Hello **world**" });
        string expected = File.ReadAllText(item.GetProperty("filePath").GetString()!);
        string uri = $"organizer://{Uri.EscapeDataString(project)}/Notes/1";

        ReadResourceResult result = await Client.ReadResourceAsync(uri);

        TextResourceContents text = result.Contents.Should().ContainSingle().Which.Should().BeOfType<TextResourceContents>().Which;
        text.MimeType.Should().Be("text/markdown");
        text.Text.Should().Be(expected);
        text.Uri.Should().Be(uri);
    }
}
