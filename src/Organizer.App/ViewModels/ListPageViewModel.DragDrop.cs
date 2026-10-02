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

    /// <summary>
    /// What dropping <paramref name="payload"/> at <paramref name="drop"/> would do (the rules are
    /// <see cref="ListDrop"/>'s); null for silently refused positions.
    /// </summary>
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
        var page = new ListDropPage(List, IsManualSort, Folder);
        ListDropDecision decision = drop.Into is not null
            ? ToDropRow(drop.Into) is { } target ? ListDrop.Onto(page, items, foreign, target) : ListDropDecision.None
            : ListDrop.Between(page, items, foreign, i => ToDropRow(Rows[i]), Rows.Count, drop.Index);
        return decision.Kind switch
        {
            DropKind.None => null,
            DropKind.Refused => DropPlan.Refused(decision.Caption),
            _ => new DropPlan(decision.Caption, () => DropAsync(
                items, foreign, decision.Parent, decision.Anchor, decision.After, decision.Reorder, decision.ParentChange, decision.Folder, decision.FolderChange)),
        };
    }

    /// <summary>A row of the page as the drop rules see it.</summary>
    private static DropRow? ToDropRow(object? row) => row switch
    {
        ItemRowVm item => new ItemDropRow(item.Model),
        SubTaskRowVm { Task: TaskRowVm task } => new SubTaskDropRow(task.Model),
        TaskGroupHeaderVm => new GroupHeaderDropRow(),
        FolderRowVm folder => new FolderDropRow(folder.Model),
        _ => null,
    };

    /// <summary>The id of the task's milestone as the list shows it; a broken parent link counts as unscheduled.</summary>
    private int? ParentOf(Item item) => ReferenceEquals(item.List, List) ? ItemTree.ParentOf(List, item)?.Id : null;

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
