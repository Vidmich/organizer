using System.Text.Json;
using ModelContextProtocol.Protocol;
using Organizer.Core.Model;

namespace Organizer.Mcp.Tests;

/// <summary>Deletions are confirmed by the user when the client can ask (elicitation), on both protocol generations.</summary>
public sealed class DeleteConfirmationTests
{
    private static ElicitResult Answer(string action) => new() { Action = action };

    [Fact]
    public async Task The_user_confirms_a_deletion_and_it_happens()
    {
        await using var server = await McpTestHost.StartAsync();
        Project work = await server.Repository.CreateProjectAsync("Work", standardLists: true);
        Item issue = await server.Repository.CreateItemAsync(work.Lists.Single(l => l.Type == ListType.Issues), new Issue { Title = "Crash" });
        var asked = new List<string>();
        await using var client = await server.ConnectAsync(request => { asked.Add(request!.Message); return Answer("accept"); });

        JsonElement result = await McpTestHost.CallAsync(client, "delete_issue", new { project = "Work", list = "Issues", id = issue.Id });

        result.GetProperty("ok").GetBoolean().Should().BeTrue();
        asked.Should().ContainSingle().Which.Should().Be("Delete issue #1 'Crash' in 'Work/Issues'? Its file goes to the Recycle Bin.");
        server.Repository.FindItem(work.Lists.Single(l => l.Type == ListType.Issues), issue.Id).Should().BeNull();
    }

    [Fact]
    public async Task A_client_of_the_handshake_protocol_cannot_be_asked_and_keeps_the_confirm_rule()
    {
        // The stateless server has no session to send a 2025-11-25 client a question on.
        await using var server = await McpTestHost.StartAsync();
        await server.Repository.CreateProjectAsync("Work", standardLists: true);
        var asked = new List<string>();
        await using var client = await server.ConnectAsync(request => { asked.Add(request!.Message); return Answer("accept"); }, "2025-11-25");

        (await McpTestHost.CallForErrorAsync(client, "delete_project", new { project = "Work" })).Should().Contain("confirm: true");
        (await McpTestHost.CallAsync(client, "delete_project", new { project = "Work", confirm = true })).GetProperty("ok").GetBoolean().Should().BeTrue();

        asked.Should().BeEmpty();
        server.Repository.FindProject("Work").Should().BeNull();
    }

    [Fact]
    public async Task An_answer_to_an_older_question_is_not_taken()
    {
        // The retry names the question it answers; when the project changed in between, the user is asked again.
        await using var server = await McpTestHost.StartAsync();
        Project work = await server.Repository.CreateProjectAsync("Work", standardLists: true);
        ItemList issues = work.Lists.Single(l => l.Type == ListType.Issues);
        var asked = new List<string>();
        await using var client = await server.ConnectAsync(request =>
        {
            asked.Add(request!.Message);
            if (asked.Count == 1)
            {
                server.Repository.CreateItemAsync(issues, new Issue { Title = "Added meanwhile" }).GetAwaiter().GetResult();
            }

            return Answer("accept");
        });

        JsonElement result = await McpTestHost.CallAsync(client, "delete_project", new { project = "Work" });

        asked.Should().HaveCount(2);
        asked[1].Should().Contain("1 item");
        result.GetProperty("ok").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_declined_deletion_deletes_nothing_even_with_confirm_true()
    {
        await using var server = await McpTestHost.StartAsync();
        Project work = await server.Repository.CreateProjectAsync("Work", standardLists: true);
        await server.Repository.CreateItemAsync(work.Lists.Single(l => l.Type == ListType.Tasks), new TaskItem { Title = "One" });
        var asked = new List<string>();
        await using var client = await server.ConnectAsync(request => { asked.Add(request!.Message); return Answer("decline"); });

        JsonElement result = await McpTestHost.CallAsync(client, "delete_project", new { project = "Work", confirm = true });

        result.GetProperty("ok").GetBoolean().Should().BeFalse();
        result.GetProperty("message").GetString().Should().Be("Not deleted: the user declined.");
        asked.Should().ContainSingle().Which.Should().Be("Delete project 'Work' with its 3 lists and 1 item? The folder goes to the Recycle Bin.");
        server.Repository.FindProject("Work").Should().NotBeNull();
    }

    [Fact]
    public async Task Dismissing_the_question_deletes_nothing_and_says_so()
    {
        await using var server = await McpTestHost.StartAsync();
        Project work = await server.Repository.CreateProjectAsync("Work", standardLists: true);
        await using var client = await server.ConnectAsync(_ => Answer("cancel"));

        JsonElement result = await McpTestHost.CallAsync(client, "delete_note_list", new { project = "Work", list = "Notes" });

        result.GetProperty("message").GetString().Should().Be("Not deleted: the user dismissed the question.");
        work.Lists.Should().Contain(l => l.Name == "Notes");
    }

    [Fact]
    public async Task Lists_folders_and_milestones_say_what_goes_with_them()
    {
        await using var server = await McpTestHost.StartAsync();
        Project work = await server.Repository.CreateProjectAsync("Work", standardLists: true);
        ItemList tasks = work.Lists.Single(l => l.Type == ListType.Tasks);
        Item release = await server.Repository.CreateItemAsync(tasks, new TaskItem { Title = "Release", IsMilestone = true });
        await server.Repository.CreateItemAsync(tasks, new TaskItem { Title = "Docs", ParentId = release.Id });
        await server.Repository.CreateItemAsync(tasks, new TaskItem { Title = "Ship", ParentId = release.Id });
        ItemList notes = work.Lists.Single(l => l.Type == ListType.Notes);
        NoteFolder recipes = await server.Repository.CreateFolderAsync(notes, null, "Recipes");
        await server.Repository.CreateFolderAsync(notes, recipes, "Sweet");
        await server.Repository.CreateItemAsync(notes, new Note { Title = "Soup", Folder = recipes });
        var asked = new List<string>();
        await using var client = await server.ConnectAsync(request => { asked.Add(request!.Message); return Answer("decline"); });

        await McpTestHost.CallAsync(client, "delete_milestone", new { project = "Work", list = "Tasks", id = release.Id });
        await McpTestHost.CallAsync(client, "delete_task_list", new { project = "Work", list = "Tasks" });
        await McpTestHost.CallAsync(client, "delete_note_folder", new { project = "Work", list = "Notes", path = "Recipes" });

        asked.Should().Equal(
            "Delete milestone #1 'Release' in 'Work/Tasks'? Its file goes to the Recycle Bin. Its 2 tasks become unscheduled.",
            "Delete the task list 'Work/Tasks' with its 3 items? The folder goes to the Recycle Bin.",
            "Delete folder 'Recipes' of 'Work/Notes' with 1 note and 1 sub-folder? It goes to the Recycle Bin.");
    }

    [Fact]
    public async Task The_default_project_is_refused_before_anyone_is_asked()
    {
        await using var server = await McpTestHost.StartAsync();
        var asked = new List<string>();
        await using var client = await server.ConnectAsync(request => { asked.Add(request!.Message); return Answer("accept"); });

        (await McpTestHost.CallForErrorAsync(client, "delete_project", new { project = Project.DefaultName })).Should().Contain("cannot be deleted");
        asked.Should().BeEmpty();
    }
}
