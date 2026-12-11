using System.ComponentModel;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Mcp.Tools;

/// <summary>
/// Notes and the folders of note lists. A note list is like a file-system folder: it holds notes
/// (files) and folders (directories, nested to any depth) that hold notes and folders in turn.
/// Folders are addressed by their path inside the list, <c>Recipes/Sweet</c>; <c>/</c> is the top level.
/// </summary>
public sealed partial class OrganizerTools
{
    // ---------------------------------------------------------------- notes

    [McpServerTool(UseStructuredContent = true, Name = "list_notes", Title = "List notes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the notes of a project — of one note list, or of every note list when list is omitted — as a page: the notes at the top level first, then folder by folder (folder says where each note is). " +
                 "folder restricts to one folder ('/' = the top level only; 'Recipes/Sweet' = that folder), with recursive also the folders below it. Bodies are left out unless includeBody is true.")]
    public ItemPage ListNotes(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list; omit for all note lists of the project.")] string? list = null,
        [Description("Path of a folder inside the list to keep only the notes in it, '/' for the top level; omit for every note of the list.")] string? folder = null,
        [Description("With folder: also the notes in the folders below it (default false).")] bool recursive = false,
        [Description("Keep notes carrying this tag.")] string? tag = null,
        [Description("Include the Markdown body of every note (default false).")] bool includeBody = false,
        [Description("Maximum number of notes to return (default 100).")] int? limit = null,
        [Description("Number of matching notes to skip (default 0).")] int? offset = null)
    {
        IReadOnlyList<ItemList> lists = ListsOf(Repository(), project, list, ListType.Notes);
        IEnumerable<Note> notes = lists
            .OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(l => NotesInOrder(l, folder, recursive));
        if (!string.IsNullOrWhiteSpace(tag))
        {
            notes = notes.Where(n => HasTag(n, tag));
        }

        return Page(notes, project.Trim(), list?.Trim(), "note", includeBody, limit, offset);
    }

    [McpServerTool(UseStructuredContent = true, Name = "get_note", Title = "Get note", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns one note with its fields (folder = the path of the folder it sits in, absent at the top level), its Markdown body and the path of its file.")]
    public ItemInfo GetNote(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Id of the note within the list.")] int id) =>
        ItemInfo.From(NoteOf(Repository(), project, list, id), includeBody: true, includePath: true);

    [McpServerTool(UseStructuredContent = true, Name = "create_note", Title = "Create note", Destructive = false, OpenWorld = false)]
    [Description("Creates a note at the end of a note list, at its top level or inside one of its folders, and returns it with its new id.")]
    public async Task<ItemInfo> CreateNote(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Title of the note.")] string title,
        [Description("Markdown body.")] string? body = null,
        [Description("Path of the folder (inside the list) to create it in, e.g. 'Recipes/Sweet'; omit or '/' for the top level.")] string? folder = null,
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
            Folder = FolderOrNull(owner, folder),
        };

        Item item = await Run(() => repository.CreateItemAsync(owner, template, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created note {Item} in {List}", item, owner);
        return ItemInfo.From(item, includeBody: false, includePath: true);
    }

    [McpServerTool(UseStructuredContent = true, Name = "update_note", Title = "Update note", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes the given fields of a note and leaves the others untouched; folder moves it into another folder of its list ('/' = the top level).")]
    public async Task<ItemInfo> UpdateNote(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Id of the note within the list.")] int id,
        [Description("New title.")] string? title = null,
        [Description("New Markdown body (replaces the whole body).")] string? body = null,
        [Description("Path of the folder (inside the list) to move the note into; '/' moves it to the top level.")] string? folder = null,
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

        if (folder is not null)
        {
            note.Folder = FolderOrNull(note.List!, folder);
        }

        if (tags is not null)
        {
            note.Tags = Clean(tags);
        }

        await Run(() => repository.SaveItemAsync(note, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP updated note {Item} in {List}", note, note.List);
        return ItemInfo.From(note, includeBody: false, includePath: true);
    }

    [McpServerTool(UseStructuredContent = true, Name = "delete_note", Title = "Delete note", Destructive = true, OpenWorld = false)]
    [Description("Deletes a note (its file goes to the Recycle Bin)." + ConfirmNote)]
    public Task<OkResult> DeleteNote(
        RequestContext<CallToolRequestParams> context,
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Id of the note within the list.")] int id,
        CancellationToken ct = default) =>
        DeleteItemAsync(context, NoteOf(Repository(), project, list, id), ct);

    // ---------------------------------------------------------------- folders

    [McpServerTool(UseStructuredContent = true, Name = "list_note_folders", Title = "List note folders", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the folders of a note list, every level, parents before their sub-folders (path, name, parent, counts, description).")]
    public IReadOnlyList<FolderInfo> ListNoteFolders(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list)
    {
        ItemList owner = ListOf(Repository(), project, list, ListType.Notes);
        return owner.AllFolders().Select(FolderInfo.From).ToArray();
    }

    [McpServerTool(UseStructuredContent = true, Name = "create_note_folder", Title = "Create note folder", Destructive = false, OpenWorld = false)]
    [Description("Creates a folder in a note list: a directory inside the list folder. The path names the new folder and, before the last '/', the existing folder it goes into ('Recipes/Sweet' creates 'Sweet' inside 'Recipes').")]
    public async Task<FolderInfo> CreateNoteFolder(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Path of the new folder inside the list, e.g. 'Recipes' or 'Recipes/Sweet'.")] string path,
        [Description("Optional description (Markdown), kept in the folder's _folder.md.")] string? description = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list, ListType.Notes);
        (NoteFolder? parent, string name) = SplitFolderPath(owner, Require(path, "path"));
        NoteFolder folder = await Run(() => repository.CreateFolderAsync(owner, parent, name, ct)).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(description))
        {
            folder.Description = CleanBody(description);
            await Run(() => repository.SaveFolderAsync(folder, ct)).ConfigureAwait(false);
        }

        _logger.LogInformation("MCP created folder {Folder}", folder);
        return FolderInfo.From(folder);
    }

    [McpServerTool(UseStructuredContent = true, Name = "update_note_folder", Title = "Update note folder", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Renames a folder, moves it under another folder of the same list ('/' = the top level) and/or replaces its description; omitted fields stay as they are. The notes and sub-folders inside move with it.")]
    public async Task<FolderInfo> UpdateNoteFolder(
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Path of the folder inside the list, e.g. 'Recipes/Sweet'.")] string path,
        [Description("New name (a single segment, no '/').")] string? newName = null,
        [Description("Path of the folder to move it into; '/' for the top level.")] string? moveTo = null,
        [Description("New description (Markdown; '' clears it).")] string? description = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list, ListType.Notes);
        NoteFolder folder = FolderOf(owner, path);
        if (newName is not null)
        {
            string name = Require(newName, "newName");
            if (name.Contains('/') || name.Contains('\\'))
            {
                throw new McpException("newName is a single folder name; use moveTo to move the folder elsewhere.");
            }

            await Run(() => repository.RenameFolderAsync(folder, name, ct)).ConfigureAwait(false);
        }

        if (moveTo is not null)
        {
            NoteFolder? target = FolderOrNull(owner, moveTo);
            if (target is not null && target.IsOrIsUnder(folder))
            {
                throw new McpException($"Cannot move folder '{folder.RelativePath}' into itself.");
            }

            await Run(() => repository.MoveFolderAsync(folder, target, ct)).ConfigureAwait(false);
        }

        if (description is not null)
        {
            folder.Description = CleanBody(description);
            await Run(() => repository.SaveFolderAsync(folder, ct)).ConfigureAwait(false);
        }

        _logger.LogInformation("MCP updated folder {Folder}", folder);
        return FolderInfo.From(folder);
    }

    [McpServerTool(UseStructuredContent = true, Name = "delete_note_folder", Title = "Delete note folder", Destructive = true, OpenWorld = false)]
    [Description("Deletes a folder with every note and sub-folder in it (the directory goes to the Recycle Bin)." + ConfirmNote + " Otherwise requires confirm: true.")]
    public async Task<OkResult> DeleteNoteFolder(
        RequestContext<CallToolRequestParams> context,
        [Description("Name of the project.")] string project,
        [Description("Name of the note list.")] string list,
        [Description("Path of the folder inside the list, e.g. 'Recipes/Sweet'.")] string path,
        [Description("Must be true to confirm the deletion when the client cannot ask the user.")] bool confirm = false,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list, ListType.Notes);
        NoteFolder folder = FolderOf(owner, path);
        int notes = folder.AllItems().Count();
        int subfolders = folder.Descendants().Count();
        string? declined = ConfirmDeletion(
            context,
            $"Delete folder '{folder.RelativePath}' of '{owner}' with {Plural(notes, "note")} and {Plural(subfolders, "sub-folder")}? It goes to the Recycle Bin.",
            confirm,
            $"Deleting folder '{folder.RelativePath}' removes {notes} note(s) and {subfolders} sub-folder(s); call again with confirm: true.");
        if (declined is not null)
        {
            return new OkResult(false, declined);
        }

        await Run(() => repository.DeleteFolderAsync(folder, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP deleted folder {Folder} of {List}", folder.RelativePath, owner);
        return new OkResult(true, $"Folder '{folder.RelativePath}' deleted with {notes} note(s).");
    }

    // ---------------------------------------------------------------- shared

    /// <summary>The notes of a list in display order: the top level first, then each folder (depth first); or one folder, optionally with the folders below it.</summary>
    private static IEnumerable<Note> NotesInOrder(ItemList list, string? folder, bool recursive)
    {
        if (folder is null)
        {
            return Level(null).Concat(list.AllFolders().SelectMany(Level));
        }

        NoteFolder? scope = FolderOrNull(list, folder);
        IEnumerable<Note> result = Level(scope);
        if (recursive)
        {
            result = result.Concat((scope is null ? list.AllFolders() : scope.Descendants()).SelectMany(Level));
        }

        return result;

        IEnumerable<Note> Level(NoteFolder? f) =>
            list.Items.OfType<Note>().Where(n => ReferenceEquals(n.Folder, f)).OrderBy(n => n.Order).ThenBy(n => n.Id).ToArray();
    }

    /// <summary>The folder at a path inside the list; "/" (or empty) is the top level (null).</summary>
    private static NoteFolder? FolderOrNull(ItemList list, string? path)
    {
        string trimmed = (path ?? "").Trim().Trim('/', '\\');
        if (trimmed.Length == 0)
        {
            return null;
        }

        return list.FindFolder(trimmed) ?? throw new McpException($"Folder '{trimmed}' not found in list '{list}'.");
    }

    /// <summary>The folder at a path inside the list; the top level is not a folder.</summary>
    private static NoteFolder FolderOf(ItemList list, string path) =>
        FolderOrNull(list, Require(path, "path")) ?? throw new McpException("The top level of the list is not a folder; give the path of a folder, e.g. 'Recipes'.");

    /// <summary>Splits "Recipes/Sweet" into the existing parent folder "Recipes" (null for the top level) and the new name "Sweet".</summary>
    private static (NoteFolder? Parent, string Name) SplitFolderPath(ItemList list, string path)
    {
        string trimmed = path.Trim().Trim('/', '\\');
        int cut = trimmed.LastIndexOfAny(['/', '\\']);
        string name = cut < 0 ? trimmed : trimmed[(cut + 1)..];
        if (name.Trim().Length == 0)
        {
            throw new McpException("The folder path must end with the name of the new folder.");
        }

        return (cut < 0 ? null : FolderOrNull(list, trimmed[..cut]), name.Trim());
    }
}
