using System.ComponentModel;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Mcp.Tools;

/// <summary>Notes. Notes form a tree: any note can hold other notes (parent), which makes it a folder.</summary>
public sealed partial class OrganizerTools
{
    [McpServerTool(Name = "list_notes", Title = "List notes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the notes of a project — of one note list, or of every note list when list is omitted — in tree order (each note followed by its sub-notes; depth says how deep), optionally only the notes inside one folder note, as a page. Bodies are left out unless includeBody is true.")]
    public ItemPage ListNotes(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list; omit for all note lists of the project.")] string? list = null,
        [Description("Id of a folder note to keep only the notes directly inside it; 0 keeps only top-level notes; omit for all notes.")] int? parent = null,
        [Description("Keep notes carrying this tag.")] string? tag = null,
        [Description("Include the Markdown body of every note (default false).")] bool includeBody = false,
        [Description("Maximum number of notes to return (default 100).")] int? limit = null,
        [Description("Number of matching notes to skip (default 0).")] int? offset = null)
    {
        IReadOnlyList<ItemList> lists = ListsOf(Repository(), project, list, ListType.Notes);
        IEnumerable<Note> notes = lists
            .OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(l => TreeOrder(l, null));
        if (parent is { } p)
        {
            notes = p > 0
                ? notes.Where(n => ItemTree.ParentOf(n.List!, n)?.Id == p)
                : notes.Where(n => ItemTree.ParentOf(n.List!, n) is null);
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            notes = notes.Where(n => HasTag(n, tag));
        }

        return Page(notes, project.Trim(), list?.Trim(), "note", includeBody, limit, offset);
    }

    [McpServerTool(Name = "get_note", Title = "Get note", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns one note with its fields (parent = the folder note it sits in, depth), its Markdown body and the path of its file.")]
    public ItemInfo GetNote(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Id of the note within the list.")] int id) =>
        ItemInfo.From(NoteOf(Repository(), project, list, id), includeBody: true, includePath: true);

    [McpServerTool(Name = "create_note", Title = "Create note", Destructive = false, OpenWorld = false)]
    [Description("Creates a note at the end of a note list, optionally inside another note (a folder), and returns it with its new id. A note becomes a folder simply by holding notes.")]
    public async Task<ItemInfo> CreateNote(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Title of the note.")] string title,
        [Description("Markdown body.")] string? body = null,
        [Description("Id of the note (in the same list) to create it inside of; omit or 0 for the top level.")] int? parent = null,
        [Description("Tags.")] string[]? tags = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list, ListType.Notes);
        var template = new Note
        {
            Title = Require(title, "title"),
            Body = CleanBody(body ?? ""),
            Tags = Clean(tags ?? []),
        };
        template.ParentId = parent is { } p ? ResolveParent(owner, template, p, "note", "parent note") : null;

        Item item = await Run(() => repository.CreateItemAsync(owner, template, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created note {Item} in {List}", item, owner);
        return ItemInfo.From(item, includeBody: false, includePath: true);
    }

    [McpServerTool(Name = "update_note", Title = "Update note", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes the given fields of a note and leaves the others untouched; parent moves it into another note (0 = top level), together with its sub-notes.")]
    public async Task<ItemInfo> UpdateNote(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Id of the note within the list.")] int id,
        [Description("New title.")] string? title = null,
        [Description("New Markdown body (replaces the whole body).")] string? body = null,
        [Description("Id of the note (in the same list) to move this note into; 0 moves it to the top level.")] int? parent = null,
        [Description("Replaces all tags (pass [] to clear).")] string[]? tags = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        Note note = NoteOf(repository, project, list, id);
        if (title is not null)
        {
            note.Title = Require(title, "title");
        }

        if (body is not null)
        {
            note.Body = CleanBody(body);
        }

        if (parent is { } p)
        {
            note.ParentId = ResolveParent(note.List!, note, p, "note", "parent note");
        }

        if (tags is not null)
        {
            note.Tags = Clean(tags);
        }

        await Run(() => repository.SaveItemAsync(note, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP updated note {Item} in {List}", note, note.List);
        return ItemInfo.From(note, includeBody: false, includePath: true);
    }

    [McpServerTool(Name = "delete_note", Title = "Delete note", Destructive = true, OpenWorld = false)]
    [Description("Deletes a note (its file goes to the Recycle Bin); the notes inside it move to the top level of the list.")]
    public Task<OkResult> DeleteNote(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Id of the note within the list.")] int id,
        CancellationToken ct = default) =>
        DeleteItemAsync(NoteOf(Repository(), project, list, id), ct);

    // ---------------------------------------------------------------- shared

    /// <summary>The notes under <paramref name="parent"/> (null = top level) in display order, each followed by its sub-notes.</summary>
    private static IEnumerable<Note> TreeOrder(ItemList list, Note? parent)
    {
        IEnumerable<Note> level = list.Items.OfType<Note>()
            .Where(n => ReferenceEquals(ItemTree.ParentOf(list, n), parent))
            .OrderBy(n => n.Order).ThenBy(n => n.Id)
            .ToArray();
        foreach (Note note in level)
        {
            yield return note;
            foreach (Note child in TreeOrder(list, note))
            {
                yield return child;
            }
        }
    }
}
