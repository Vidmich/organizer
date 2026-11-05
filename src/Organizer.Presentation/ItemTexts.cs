using Organizer.Core.Model;

namespace Organizer.Presentation;

/// <summary>How items are named in captions, menus and messages.</summary>
public static class ItemTexts
{
    /// <summary>The item's title, or <c>#12</c> when it has none.</summary>
    public static string Name(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Title.Length > 0 ? item.Title : $"#{item.Id}";
    }

    /// <summary>
    /// <c>#12</c>: the number Organizer gives the item in its list, which the MCP tools and AI
    /// assistants refer to it by. Shown apart from the title, which is the editable part.
    /// </summary>
    public static string Number(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return $"#{item.Id}";
    }

    /// <summary>
    /// <see cref="Number"/> for showing beside <see cref="Name"/>, or empty when the item has no
    /// title (its name already is the number).
    /// </summary>
    public static string NumberBesideName(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Title.Length > 0 ? Number(item) : "";
    }

    /// <summary>"Issue number 12, given by Organizer: it cannot be changed. AI assistants refer to the issue by it."</summary>
    public static string NumberTooltip(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string noun = NounOf(item);
        return $"{char.ToUpperInvariant(noun[0])}{noun[1..]} number {item.Id}, given by Organizer: it cannot be changed. "
            + $"AI assistants refer to the {noun} by it.";
    }

    /// <summary>"'Crash on start'" (or "#12") for one item, "3 issues" for several.</summary>
    public static string Describe(IReadOnlyList<Item> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 1)
        {
            Item item = items[0];
            return item.Title.Length > 0 ? $"'{item.Title}'" : $"#{item.Id}";
        }

        return Plural(items.Count, NounOf(items[0]));
    }

    /// <summary>"issue", "milestone", "task" or "note".</summary>
    public static string NounOf(Item item) => item switch
    {
        Issue => "issue",
        TaskItem { IsMilestone: true } => "milestone",
        TaskItem => "task",
        _ => "note",
    };

    /// <summary>Singular noun for the items of a list type ("issue", "task", "note").</summary>
    public static string NounOf(ListType type) => type switch
    {
        ListType.Issues => "issue",
        ListType.Tasks => "task",
        _ => "note",
    };

    /// <summary>"1 task", "3 tasks".</summary>
    public static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
