using Organizer.Core.Markdown;
using Organizer.Core.Model;

namespace Organizer.Core.History;

/// <summary>Who made a change recorded in an item's history.</summary>
public enum HistorySource
{
    /// <summary>Not known: the version an item had when its history began.</summary>
    Unknown,

    /// <summary>The Organizer app (its pages, the tree, drag and drop).</summary>
    App,

    /// <summary>A tool call through the MCP server (an AI assistant).</summary>
    Mcp,

    /// <summary>The file was changed outside Organizer (an editor, a sync tool, git).</summary>
    Outside,
}

/// <summary>What a history entry records.</summary>
public enum HistoryKind
{
    /// <summary>The version an item had when its history began (it was created before history was kept).</summary>
    Recorded,

    Created,

    Edited,

    /// <summary>Moved to another list (and got a new number there).</summary>
    Moved,

    /// <summary>Brought back to an earlier version.</summary>
    Restored,
}

/// <summary>
/// One field that changed: <c>status: open → resolved</c>. Values are the texts the file uses
/// ("in-progress", "2026-11-04", "bug, ui"); null where the field had no value.
/// </summary>
public sealed record FieldChange(string Field, string? From, string? To);

/// <summary>
/// One version of an issue or task: when and by whom it was made, what changed from the version
/// before, and the whole item file as it was then (<see cref="Text"/>), so it can be shown or
/// restored. See <see cref="ItemHistoryFile"/> for how entries are kept.
/// </summary>
public sealed record HistoryEntry(
    DateTimeOffset At,
    HistorySource Source,
    HistoryKind Kind,
    ListType Type,
    IReadOnlyList<FieldChange> Changes,
    bool BodyChanged,
    string Text)
{
    /// <summary>
    /// True for an entry that is not in the history file: the current state of an item whose file
    /// was changed while Organizer did not see it (or that has no history yet). The next change
    /// records it.
    /// </summary>
    public bool IsUnrecorded { get; init; }

    /// <summary>The item as it was in this version (detached: no list, no file).</summary>
    public Item ToItem(ItemMapper? mapper = null) =>
        (mapper ?? ItemMapper.Default).ToItem(FrontMatterSerializer.Parse(Text), Type);
}
