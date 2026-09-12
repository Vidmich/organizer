using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// Moving and reordering (drag &amp; drop, "Move to ▸") and the single-level undo for it. The
/// operations here are shared by the tree and the list page; each records how to revert itself.
/// </summary>
public sealed partial class MainViewModel
{
    private UndoEntry? _undo;

    /// <summary>True while a move or reorder can be undone with Ctrl+Z.</summary>
    [ObservableProperty]
    public partial bool CanUndo { get; set; }

    // ----- undo --------------------------------------------------------------------------------

    /// <summary>Remembers how to revert the last move/reorder; replaces the previous entry (single level).</summary>
    public void RecordUndo(string description, Func<Task> revert)
    {
        ArgumentNullException.ThrowIfNull(revert);
        _undo = new UndoEntry(description, revert);
        CanUndo = true;
    }

    public void ClearUndo()
    {
        _undo = null;
        CanUndo = false;
    }

    /// <summary>Ctrl+Z: reverts the last move or reorder (in memory: the reverse operation is run through the repository).</summary>
    [RelayCommand]
    private Task Undo() => RunAsync("Undo", async () =>
    {
        UndoEntry? entry = _undo;
        if (entry is null)
        {
            return;
        }

        ClearUndo();
        await entry.Revert();
        ShowMessage(InfoBarSeverity.Success, "Undone", entry.Description);
    });

    // ----- items ---------------------------------------------------------------------------------

    /// <summary>
    /// Moves items to another list, asking first when the target has another type (fields are
    /// converted or dropped) or when one of them is open in the editor with unsaved changes.
    /// Returns the original/new instance pairs (the originals are detached), or null when the user cancelled.
    /// </summary>
    public async Task<IReadOnlyList<MovedItem>?> MoveItemsAsync(IReadOnlyList<Item> items, ItemList target, bool confirm = true)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(target);
        IOrganizerRepository repo = RequireRepository();
        var moving = items.Where(i => i.List is not null && !ReferenceEquals(i.List, target)).ToList();
        if (moving.Count == 0)
        {
            return [];
        }

        if (confirm)
        {
            ItemList source = moving[0].List!;
            if (source.Type != target.Type
                && !await _dialogs.ConfirmAsync(ConvertTitle(moving, target.Type), ConvertMessage(source.Type, target.Type), "Convert"))
            {
                return null;
            }

            foreach (Item item in moving)
            {
                if (_navigation.IsCurrent(item) && !await _navigation.ConfirmLeaveAsync())
                {
                    return null; // the editor has unsaved changes and the user kept them
                }
            }
        }

        var moved = new List<MovedItem>(moving.Count);
        foreach (Item item in moving)
        {
            moved.Add(new MovedItem(item, await repo.MoveItemAsync(item, target)));
        }

        return moved;
    }

    /// <summary>
    /// Drop of items on a list, folder or item node: moves them there (after confirmation) and, for
    /// a drop on an item, places them before it (and in its folder). Records the undo.
    /// </summary>
    public Task DropItemsAsync(IReadOnlyList<Item> items, ItemList target, Item? before = null, NoteFolder? folder = null) => RunAsync("Move", async () =>
    {
        ArgumentNullException.ThrowIfNull(items);
        IOrganizerRepository repo = RequireRepository();
        ItemList? source = items.Count > 0 ? items[0].List : null;
        if (source is null)
        {
            return;
        }

        folder ??= before?.Folder; // dropping before a note puts the items in that note's folder
        string what = Describe(items);
        if (ReferenceEquals(source, target))
        {
            if (before is null || items.Any(i => ReferenceEquals(i, before)))
            {
                return;
            }

            List<Item> previous = Ordered(target);
            List<(Item Item, NoteFolder? Previous)> folderChanges = await SetFolderAsync(items, folder);
            await repo.ReorderAsync(target, Arrange(previous, items, before, after: false));
            RecordUndo(folderChanges.Count > 0 ? $"move of {what}" : $"reorder of {what}", async () =>
            {
                await RestoreFoldersAsync(folderChanges);
                await repo.ReorderAsync(target, previous);
            });
            return;
        }

        List<Item> sourceBefore = Ordered(source);
        IReadOnlyList<MovedItem>? moved = await MoveItemsAsync(items, target);
        if (moved is null || moved.Count == 0)
        {
            return;
        }

        var arrived = moved.Select(m => m.Moved).ToList();
        await SetFolderAsync(arrived, folder);
        if (before is not null && ReferenceEquals(before.List, target))
        {
            await repo.ReorderAsync(target, Arrange(Ordered(target), arrived, before, after: false));
        }

        RecordUndo($"move of {what} to {target}", () => MoveBackAsync(moved, source, sourceBefore));
        // The tree follows the ItemMoved event: a selected item stays selected in its new list.
    });

    /// <summary>Puts <paramref name="items"/> into <paramref name="folder"/> (null = the top level of their list), saving the ones that move; returns what changed for the undo.</summary>
    private async Task<List<(Item Item, NoteFolder? Previous)>> SetFolderAsync(IReadOnlyList<Item> items, NoteFolder? folder)
    {
        IOrganizerRepository repo = RequireRepository();
        var changed = new List<(Item, NoteFolder?)>();
        foreach (Item item in items.Where(i => i.List is not null && !ReferenceEquals(i.Folder, folder) && (folder is null || ReferenceEquals(folder.List, i.List))))
        {
            changed.Add((item, item.Folder));
            item.Folder = folder;
            await repo.SaveItemAsync(item);
        }

        return changed;
    }

    private async Task RestoreFoldersAsync(List<(Item Item, NoteFolder? Previous)> changes)
    {
        IOrganizerRepository repo = RequireRepository();
        foreach ((Item item, NoteFolder? previous) in changes)
        {
            if (item.List is not null && (previous is null || item.List.AllFolders().Contains(previous)))
            {
                item.Folder = previous;
                await repo.SaveItemAsync(item);
            }
        }
    }

    /// <summary>
    /// Moves notes into <paramref name="folder"/> (null = the top level of the list) within their
    /// list; the tree and the list page follow the ItemChanged events. Records the undo.
    /// </summary>
    public Task AssignFolderAsync(IReadOnlyList<Item> items, NoteFolder? folder) => RunAsync("Move", async () =>
    {
        ArgumentNullException.ThrowIfNull(items);
        List<(Item Item, NoteFolder? Previous)> changed = await SetFolderAsync(items, folder);
        if (changed.Count == 0)
        {
            return;
        }

        RecordUndo($"move of {Describe(changed.Select(c => c.Item).ToList())}", () => RestoreFoldersAsync(changed));
    });

    /// <summary>Undo of a cross-list move: moves the (again new) instances back and restores the source order.</summary>
    internal async Task MoveBackAsync(IReadOnlyList<MovedItem> moved, ItemList source, List<Item> sourceBefore)
    {
        IOrganizerRepository repo = RequireRepository();
        var still = moved.Where(m => m.Moved.List is not null && !ReferenceEquals(m.Moved.List, source)).ToList();
        IReadOnlyList<MovedItem>? back = await MoveItemsAsync(still.Select(m => m.Moved).ToList(), source, confirm: false);
        if (back is null || back.Count == 0)
        {
            return;
        }

        // Put every returned item where its original used to be.
        var replacement = new Dictionary<Item, Item>(ReferenceEqualityComparer.Instance);
        foreach (MovedItem pair in back)
        {
            Item original = still.First(m => ReferenceEquals(m.Moved, pair.Original)).Original;
            replacement[original] = pair.Moved;
        }

        List<Item> restored = sourceBefore
            .Select(i => replacement.TryGetValue(i, out Item? b) ? b : i)
            .Where(i => ReferenceEquals(i.List, source))
            .ToList();
        await repo.ReorderAsync(source, restored);
    }

    // ----- lists ---------------------------------------------------------------------------------

    /// <summary>Drop of a list on another project: moves the folder. Records the undo.</summary>
    public Task DropListAsync(ItemList list, Project target) => RunAsync("Move list", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        Project source = list.Project;
        if (ReferenceEquals(source, target))
        {
            return;
        }

        List<ItemList> previousLists = source.Lists.OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        await repo.MoveListAsync(list, target);
        RecordUndo($"move of list '{list.Name}' to {target.Name}", async () =>
        {
            await repo.MoveListAsync(list, source); // appends it; the reorder puts it back where it was
            await repo.ReorderListsAsync(source, previousLists.Where(l => ReferenceEquals(l.Project, source)).ToList());
        });
    });

    /// <summary>Drop of a list on a sibling list: places it before that sibling. Records the undo.</summary>
    public Task DropListBeforeAsync(ItemList list, ItemList before) => RunAsync("Reorder lists", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        Project project = list.Project;
        if (!ReferenceEquals(before.Project, project) || ReferenceEquals(list, before))
        {
            return;
        }

        List<ItemList> previous = project.Lists.OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var arranged = previous.Where(l => !ReferenceEquals(l, list)).ToList();
        arranged.Insert(arranged.IndexOf(before), list);
        await repo.ReorderListsAsync(project, arranged);
        RecordUndo($"reorder of list '{list.Name}'", () => repo.ReorderListsAsync(project, previous));
    });

    // ----- planning tree drops -------------------------------------------------------------------

    /// <summary>What dropping <paramref name="payload"/> on <paramref name="target"/> in the tree would do.</summary>
    public DropPlan? PlanTreeDrop(DragPayload payload, TreeNodeViewModel target)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(target);
        if (_repository is null)
        {
            return null;
        }

        if (payload.List is { } list)
        {
            return target switch
            {
                ProjectNodeVm p when !ReferenceEquals(p.Model, list.Project) =>
                    new DropPlan($"Move to {p.Model.Name}", () => DropListAsync(list, p.Model)),
                ListNodeVm l when ReferenceEquals(l.Model.Project, list.Project) && !ReferenceEquals(l.Model, list) =>
                    new DropPlan($"Move before {l.Model.Name}", () => DropListBeforeAsync(list, l.Model)),
                ListNodeVm l when !ReferenceEquals(l.Model, list) => DropPlan.Refused("Drop on a project to move the list"),
                _ => null,
            };
        }

        if (payload.Folder is { } dragged)
        {
            return PlanFolderDrop(dragged, target);
        }

        IReadOnlyList<Item> items = payload.Items;
        ItemList? source = payload.SourceList;
        if (source is null)
        {
            return null;
        }

        string what = Describe(items);
        bool nestable = items.All(i => i.CanBeNested); // tasks (not milestones)
        switch (target)
        {
            case ListNodeVm l when !ReferenceEquals(l.Model, source):
                return new DropPlan($"Move {what} to {l.Model}", () => DropItemsAsync(items, l.Model));

            case ListNodeVm when nestable && items.Any(i => ItemTree.ParentOf(source, i) is not null):
                return new DropPlan($"Move {what} to Unscheduled", () => AssignParentAsync(items, null));

            case ListNodeVm when items.Any(i => i.Folder is not null):
                return new DropPlan($"Move {what} to the top level", () => AssignFolderAsync(items, null));

            case NewItemNodeVm n when !ReferenceEquals(n.List.Model, source):
                return new DropPlan($"Move {what} to {n.List.Model}", () => DropItemsAsync(items, n.List.Model));

            case FolderNodeVm f:
                if (ReferenceEquals(f.List.Model, source))
                {
                    return items.All(i => ReferenceEquals(i.Folder, f.Model))
                        ? DropPlan.Refused($"Already in '{f.Name}'")
                        : new DropPlan($"Move {what} into '{f.Name}'", () => AssignFolderAsync(items, f.Model));
                }

                return new DropPlan($"Move {what} to {f.List.Model}, into '{f.Name}'", () => DropItemsAsync(items, f.List.Model, folder: f.Model));

            case ItemNodeVm { CanHoldItems: true } c when nestable && ReferenceEquals(c.List.Model, source):
                if (items.Any(i => ItemTree.IsOrIsUnder(source, c.Model, i)))
                {
                    return DropPlan.Refused($"Cannot move {what} into itself");
                }

                return items.All(i => ItemTree.ParentOf(source, i)?.Id == c.Model.Id)
                    ? DropPlan.Refused($"Already in '{c.Name}'")
                    : new DropPlan($"Move {what} to milestone '{c.Name}'", () => AssignParentAsync(items, c.Model));

            case ItemNodeVm n when !payload.Contains(n.Model):
                return ReferenceEquals(n.List.Model, source)
                    ? new DropPlan($"Move {what} before '{n.Name}'", () => DropItemsAsync(items, source, n.Model))
                    : new DropPlan($"Move {what} to {n.List.Model}, before '{n.Name}'", () => DropItemsAsync(items, n.List.Model, n.Model));

            case ProjectNodeVm:
                return DropPlan.Refused("Drop on a list");

            default:
                return null;
        }
    }

    /// <summary>A folder dragged in the tree goes into another folder or to the top level of its own list.</summary>
    private DropPlan? PlanFolderDrop(NoteFolder folder, TreeNodeViewModel target)
    {
        switch (target)
        {
            case ListNodeVm l when ReferenceEquals(l.Model, folder.List):
                return folder.Parent is null
                    ? DropPlan.Refused("Already at the top level")
                    : new DropPlan($"Move folder '{folder.Name}' to the top level", () => DropFolderAsync(folder, null));

            case FolderNodeVm f when ReferenceEquals(f.List.Model, folder.List):
                if (f.Model.IsOrIsUnder(folder))
                {
                    return DropPlan.Refused($"Cannot move folder '{folder.Name}' into itself");
                }

                return ReferenceEquals(folder.Parent, f.Model)
                    ? DropPlan.Refused($"Already in '{f.Name}'")
                    : new DropPlan($"Move folder '{folder.Name}' into '{f.Name}'", () => DropFolderAsync(folder, f.Model));

            case ListNodeVm or FolderNodeVm or ItemNodeVm or NewItemNodeVm:
                return DropPlan.Refused("Folders stay in their list; drop on a folder or on the list");

            default:
                return null;
        }
    }

    /// <summary>Drop of a folder on a folder or its list: moves it there. Records the undo.</summary>
    public Task DropFolderAsync(NoteFolder folder, NoteFolder? target) => RunAsync("Move folder", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        NoteFolder? previous = folder.Parent;
        if (ReferenceEquals(previous, target))
        {
            return;
        }

        await repo.MoveFolderAsync(folder, target);
        RecordUndo($"move of folder '{folder.Name}'", () => repo.MoveFolderAsync(folder, previous));
    });

    /// <summary>
    /// Nests <paramref name="items"/> under <paramref name="parent"/> (a milestone; null =
    /// unscheduled) by rewriting their parent links; the tree follows the ItemChanged events.
    /// </summary>
    public Task AssignParentAsync(IReadOnlyList<Item> items, Item? parent) => RunAsync("Move", async () =>
    {
        ArgumentNullException.ThrowIfNull(items);
        IOrganizerRepository repo = RequireRepository();
        var changed = new List<(Item Item, int? Previous)>();
        foreach (Item item in items.Where(i => i.CanBeNested && i.ParentId != parent?.Id))
        {
            changed.Add((item, item.ParentId));
            item.ParentId = parent?.Id;
            await repo.SaveItemAsync(item);
        }

        if (changed.Count == 0)
        {
            return;
        }

        string what = Describe(changed.Select(c => c.Item).ToList());
        RecordUndo($"milestone change of {what}", async () =>
        {
            foreach ((Item item, int? previous) in changed)
            {
                item.ParentId = previous;
                await repo.SaveItemAsync(item);
            }
        });
    });

    // ----- helpers -------------------------------------------------------------------------------

    /// <summary>The items of a list in their manual order.</summary>
    public static List<Item> Ordered(ItemList list) =>
        list.Items.OrderBy(i => i.Order).ThenBy(i => i.Id).ToList();

    /// <summary>
    /// <paramref name="ordered"/> with <paramref name="moving"/> taken out and re-inserted before
    /// (or after) <paramref name="anchor"/>; a null anchor appends. When the anchor is itself one of
    /// the moving items the nearest item outside the selection in that direction is used instead.
    /// </summary>
    public static List<Item> Arrange(IReadOnlyList<Item> ordered, IReadOnlyList<Item> moving, Item? anchor, bool after)
    {
        var moved = new HashSet<Item>(moving, ReferenceEqualityComparer.Instance);
        var result = ordered.Where(i => !moved.Contains(i)).ToList();
        var block = ordered.Where(moved.Contains).ToList();
        int index = result.Count;
        if (anchor is not null)
        {
            int at = IndexOf(ordered, anchor);
            if (at >= 0)
            {
                // Walk away from the selection until an item that stays put is found.
                int step = after ? 1 : -1;
                int probe = at;
                while (probe >= 0 && probe < ordered.Count && moved.Contains(ordered[probe]))
                {
                    probe += step;
                }

                if (probe < 0)
                {
                    index = 0;
                }
                else if (probe >= ordered.Count)
                {
                    index = result.Count;
                }
                else
                {
                    index = IndexOf(result, ordered[probe]) + (after ? 1 : 0);
                }
            }
        }

        result.InsertRange(index, block);
        return result;
    }

    private static int IndexOf(IReadOnlyList<Item> items, Item item)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], item))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>"'Crash on start'" or "3 issues".</summary>
    public static string Describe(IReadOnlyList<Item> items)
    {
        if (items.Count == 1)
        {
            Item item = items[0];
            return item.Title.Length > 0 ? $"'{item.Title}'" : $"#{item.Id}";
        }

        return Plural(items.Count, NounOf(items[0]));
    }

    private static string NounOf(Item item) => item switch
    {
        Issue => "issue",
        TaskItem { IsMilestone: true } => "milestone",
        TaskItem => "task",
        _ => "note",
    };

    /// <summary>Singular noun for the items of a list type ("issue", "task", "note").</summary>
    internal static string NounOf(ListType type) => type switch
    {
        ListType.Issues => "issue",
        ListType.Tasks => "task",
        _ => "note",
    };

    private static string ConvertTitle(IReadOnlyList<Item> items, ListType target)
    {
        string noun = NounOf(target);
        string article = noun[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an" : "a";
        return items.Count == 1
            ? $"Convert {Describe(items)} to {article} {noun}?"
            : $"Convert {Describe(items)} to {noun}s?";
    }

    private static string ConvertMessage(ListType from, ListType to) => (from, to) switch
    {
        (ListType.Issues, ListType.Tasks) => "The target list holds tasks: a closed issue becomes a done task, labels become tags, the status is dropped.",
        (ListType.Issues, ListType.Notes) => "The target list holds notes: status and priority are dropped, labels become tags.",
        (ListType.Tasks, ListType.Issues) => "The target list holds issues: a done task becomes a closed issue; due date and milestone are dropped.",
        (ListType.Tasks, ListType.Notes) => "The target list holds notes: done state, due date, priority and milestone are dropped.",
        (ListType.Notes, ListType.Issues) => "The target list holds issues: the note becomes an open issue with medium priority.",
        (ListType.Notes, ListType.Tasks) => "The target list holds tasks: the note becomes an open task with medium priority.",
        _ => "The item is converted to the target list's type.",
    };

    private sealed record UndoEntry(string Description, Func<Task> Revert);
}

/// <summary>Result of moving one item to another list: the detached original and its replacement.</summary>
public sealed record MovedItem(Item Original, Item Moved);
