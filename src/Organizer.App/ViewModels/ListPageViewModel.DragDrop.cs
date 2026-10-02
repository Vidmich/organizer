using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// Dropping rows on the list page: reordering, nesting tasks under a milestone,
/// moving notes into folders, and dropping items from other lists.
/// </summary>
public sealed partial class ListPageViewModel
{
    // ----- drag & drop --------------------------------------------------------------------------

    /// <summary>What dropping <paramref name="payload"/> at <paramref name="drop"/> would do; null for silently refused positions.</summary>
    public DropPlan? PlanDrop(DragPayload payload, RowDrop drop)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(drop);
        if (!payload.IsItems || payload.SourceList is null || _repository is null || _disposed)
        {
            return null;
        }

        bool foreign = !ReferenceEquals(payload.SourceList, List);
        IReadOnlyList<Item> items = payload.Items;
        var nestable = items.Where(i => i.CanBeNested).ToList(); // tasks (not milestones)
        string what = MainViewModel.Describe(items);

        if (drop.Into is not null)
        {
            if (Type == ListType.Issues)
            {
                return null;
            }

            switch (drop.Into)
            {
                case FolderRowVm folderRow:
                    if (!foreign && items.All(i => ReferenceEquals(i.Folder, folderRow.Model)))
                    {
                        return null;
                    }

                    return new DropPlan(
                        $"Move {what} into '{folderRow.Name}'",
                        () => DropAsync(items, foreign, null, anchor: null, after: false, reorder: false, parentChange: false, folder: folderRow.Model, folderChange: true));

                case ItemRowVm { Model.CanHoldItems: true } container when !payload.Contains(container.Model):
                    if (!foreign && nestable.Count == 0)
                    {
                        return DropPlan.Refused("Milestones cannot be nested");
                    }

                    if (!foreign && items.Any(i => ItemTree.IsOrIsUnder(List, container.Model, i)))
                    {
                        return DropPlan.Refused($"Cannot move {what} into itself");
                    }

                    if (!foreign && nestable.All(t => ParentOf(t) == container.Id))
                    {
                        return null;
                    }

                    return new DropPlan(
                        $"Move {what} to milestone '{TitleOf(container.Id)}'",
                        () => DropAsync(items, foreign, container.Id, anchor: null, after: false, reorder: false, parentChange: true));

                case TaskGroupHeaderVm:
                    if (!foreign && (nestable.Count == 0 || nestable.All(t => ParentOf(t) is null)))
                    {
                        return null;
                    }

                    return new DropPlan(
                        $"Move {what} to Unscheduled",
                        () => DropAsync(items, foreign, null, anchor: null, after: false, reorder: false, parentChange: true));

                default:
                    return null;
            }
        }

        object? above = drop.Index > 0 && drop.Index - 1 < Rows.Count ? Rows[drop.Index - 1] : null;
        object? below = drop.Index >= 0 && drop.Index < Rows.Count ? Rows[drop.Index] : null;
        if (below is SubTaskRowVm belowSub)
        {
            // Between a task and its sub-tasks, or among them: after the task (its sub-tasks follow it anyway).
            above = belowSub.Task;
            below = Rows.SkipWhile(r => !ReferenceEquals(r, belowSub)).FirstOrDefault(r => r is not SubTaskRowVm);
        }
        else if (above is SubTaskRowVm aboveSub)
        {
            above = aboveSub.Task;
        }

        bool aboveDragged = above is ItemRowVm a && payload.Contains(a.Model);
        bool belowDragged = below is ItemRowVm b && payload.Contains(b.Model);
        if (!foreign && (aboveDragged && belowDragged || aboveDragged && below is null || belowDragged && above is null))
        {
            return null; // dropping the selection onto its own edge changes nothing
        }

        Item? anchor;
        bool after;
        if (below is ItemRowVm belowRow)
        {
            anchor = belowRow.Model;
            after = false;
        }
        else if (above is ItemRowVm aboveRow)
        {
            anchor = aboveRow.Model;
            after = true;
        }
        else
        {
            anchor = null;
            after = false;
        }

        bool grouped = Type == ListType.Tasks;
        int? parent = grouped ? GroupOf(above, below) : null;
        if (!foreign && parent is { } target && items.Any(i => _rows.Keys.FirstOrDefault(k => k.Id == target) is { } t && ItemTree.IsOrIsUnder(List, t, i)))
        {
            return DropPlan.Refused($"Cannot move {what} into itself");
        }

        bool parentChange = grouped && (foreign ? parent is not null : nestable.Any(t => ParentOf(t) != parent));
        // Notes dropped between the rows land in the shown folder (from the filter's flat hit list, too).
        bool folderChange = IsNotes && (foreign ? Folder is not null : items.Any(i => !ReferenceEquals(i.Folder, Folder)));
        bool reorder = IsManualSort;
        if (!foreign && !reorder && !parentChange && !folderChange)
        {
            return DropPlan.Refused("Sort by 'Manual order' to reorder");
        }

        string caption;
        if (foreign)
        {
            caption = $"Move {what} here";
        }
        else if (parentChange)
        {
            caption = parent is { } id ? $"Move {what} to milestone '{TitleOf(id)}'" : $"Move {what} to Unscheduled";
        }
        else if (folderChange)
        {
            caption = Folder is null ? $"Move {what} to the top level" : $"Move {what} into '{Folder.Name}'";
        }
        else
        {
            caption = below is ItemRowVm bl ? $"Move {what} before '{bl.Title}'"
                : above is ItemRowVm ab ? $"Move {what} after '{ab.Title}'"
                : $"Move {what} to the end";
        }

        return new DropPlan(caption, () => DropAsync(items, foreign, parent, anchor, after, reorder, parentChange, Folder, folderChange));
    }

    /// <summary>
    /// The milestone (null = unscheduled) a task inserted between <paramref name="above"/>
    /// and <paramref name="below"/> belongs to: the group of the row below, else of the row above
    /// (a milestone's tasks follow it directly, so right after a milestone means inside it).
    /// </summary>
    private int? GroupOf(object? above, object? below)
    {
        if (below is ItemRowVm { Model.CanBeNested: true } next)
        {
            return ParentOf(next.Model);
        }

        return above switch
        {
            TaskRowVm { IsMilestone: true } milestone => milestone.Id,
            ItemRowVm previous => ParentOf(previous.Model),
            _ => null,
        };
    }

    /// <summary>The id of the task's milestone as the list shows it; a broken parent link counts as unscheduled.</summary>
    private int? ParentOf(Item item) => ReferenceEquals(item.List, List) ? ItemTree.ParentOf(List, item)?.Id : null;

    /// <summary>A parent id that points to no milestone in this list counts as unscheduled.</summary>
    private int? NormalizeParent(int? parentId) =>
        parentId is { } id && _rows.Values.OfType<TaskRowVm>().Any(r => r.Model.IsMilestone && r.Id == id) ? id : null;

    private string TitleOf(int id) => _rows.Values.FirstOrDefault(r => r.Id == id) switch
    {
        TaskRowVm task => task.MilestoneMenuText,
        _ => $"#{id}",
    };

    /// <summary>
    /// Applies a drop: items from another list are moved here first (with the owner's
    /// confirmations), then the milestone is set on the tasks / the folder on the notes and the
    /// manual order updated. One undo entry reverts all of it.
    /// </summary>
    private Task DropAsync(IReadOnlyList<Item> items, bool foreign, int? parent, Item? anchor, bool after, bool reorder, bool parentChange, NoteFolder? folder = null, bool folderChange = false) => RunAsync("Move", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        ItemList? source = items.Count > 0 ? items[0].List : null;
        if (source is null)
        {
            return;
        }

        string what = MainViewModel.Describe(items);
        List<Item> targetBefore = MainViewModel.Ordered(List);
        List<Item> sourceBefore = foreign ? MainViewModel.Ordered(source) : targetBefore;
        IReadOnlyList<MovedItem>? moved = null;
        IReadOnlyList<Item> working = items;
        if (foreign)
        {
            moved = await _owner.MoveItemsAsync(items, List);
            if (moved is null || moved.Count == 0 || _disposed)
            {
                return;
            }

            working = moved.Select(m => m.Moved).ToList();
        }

        if (anchor is not null && !ReferenceEquals(anchor.List, List))
        {
            anchor = null; // disappeared while a dialog was open
        }

        var parentChanges = new List<(Item Item, int? Previous)>();
        if (parentChange)
        {
            foreach (Item item in working.Where(i => i.CanBeNested && i.ParentId != parent))
            {
                parentChanges.Add((item, item.ParentId));
                item.ParentId = parent;
                await repo.SaveItemAsync(item);
            }
        }

        var folderChanges = new List<(Item Item, NoteFolder? Previous)>();
        if (folderChange)
        {
            foreach (Item item in working.Where(i => !ReferenceEquals(i.Folder, folder)))
            {
                folderChanges.Add((item, item.Folder));
                item.Folder = folder;
                await repo.SaveItemAsync(item);
            }
        }

        if (reorder)
        {
            await repo.ReorderAsync(List, MainViewModel.Arrange(MainViewModel.Ordered(List), working, anchor, after));
        }

        string description = foreign ? $"move of {what} to {List}"
            : parentChanges.Count > 0 ? $"milestone change of {what}"
            : folderChanges.Count > 0 ? $"move of {what}"
            : $"reorder of {what}";
        _owner.RecordUndo(description, async () =>
        {
            if (moved is not null)
            {
                await _owner.MoveBackAsync(moved, source, sourceBefore);
                return;
            }

            foreach ((Item item, int? previous) in parentChanges)
            {
                if (ReferenceEquals(item.List, List))
                {
                    item.ParentId = previous;
                    await repo.SaveItemAsync(item);
                }
            }

            foreach ((Item item, NoteFolder? previous) in folderChanges)
            {
                if (ReferenceEquals(item.List, List) && (previous is null || List.AllFolders().Contains(previous)))
                {
                    item.Folder = previous;
                    await repo.SaveItemAsync(item);
                }
            }

            if (reorder)
            {
                await repo.ReorderAsync(List, targetBefore.Where(i => ReferenceEquals(i.List, List)).ToList());
            }
        });

        if (!_disposed)
        {
            foreach (Item item in working)
            {
                FindRow(item)?.Refresh();
            }

            ApplyView(reset: false);
        }
    });

    [RelayCommand]
    private void ClearFilter()
    {
        FilterText = "";
        StatusFilterIndex = 0;
        HideCompleted = false;
    }

    [RelayCommand]
    private void ClearSelection() => SelectionClearRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Saves an inline edit made by a row; on failure the row is refreshed and the error shown.</summary>
    internal async Task SaveRowAsync(ItemRowVm row, string what)
    {
        try
        {
            await RequireRepository().SaveItemAsync(row.Model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} of #{Id} in '{List}' failed", what, row.Id, List);
            _owner.ShowMessage(InfoBarSeverity.Error, $"{what} failed", ex.Message);
        }

        if (!_disposed)
        {
            row.Refresh();
            ApplyView(reset: false);
        }
    }

    private Task BulkAsync<TRow>(string action, IEnumerable<TRow> rows, Action<TRow> apply) where TRow : ItemRowVm => RunAsync(action, async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        foreach (TRow row in rows.ToList())
        {
            apply(row);
            await repo.SaveItemAsync(row.Model);
            row.Refresh();
        }

        ApplyView(reset: false);
    });

    /// <summary>The rows a row-level command acts on: the selection when the row belongs to it, else just the row (or the selection for null).</summary>
    private List<ItemRowVm> Targets(ItemRowVm? row) =>
        row is null || _selected.Contains(row) ? [.. _selected] : [row];

    private IOrganizerRepository RequireRepository() =>
        _repository ?? throw new InvalidOperationException("No data folder is open.");

    private async Task RunAsync(string action, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed in list '{List}'", action, List);
            _owner.ShowMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
        }
    }

    private void Run(string action, Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed in list '{List}'", action, List);
            _owner.ShowMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
        }
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_repository is not null)
        {
            _repository.Changed -= OnRepositoryChanged;
        }
    }

    private sealed record ViewState(string SortKey, string Filter, int StatusFilter, bool HideCompleted, HashSet<int> Collapsed);
}
