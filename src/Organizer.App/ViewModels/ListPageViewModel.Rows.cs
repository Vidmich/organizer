using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Organizer.Core.Collections;
using Organizer.Core.Model;
using Organizer.Core.Search;

namespace Organizer.App.ViewModels;

/// <summary>
/// Building the rows of the page: issues and notes flat or by folder, tasks grouped
/// under their milestones with sub-tasks, filtered, sorted and collapsed.
/// </summary>
public sealed partial class ListPageViewModel
{
    // ----- building the view --------------------------------------------------------------------

    /// <summary>Rows for every item in scope: all items of the list, or the ones in the folder and below it (the filter searches those flat).</summary>
    private void LoadRows()
    {
        var alive = new HashSet<Item>(List.Items.Where(InScope), ReferenceEqualityComparer.Instance);
        foreach (Item stale in _rows.Keys.Where(k => !alive.Contains(k)).ToArray())
        {
            RemoveRow(_rows[stale]);
        }

        foreach (Item item in alive)
        {
            EnsureRow(item);
        }
    }

    /// <summary>True when the item belongs to the page: any item of the list, or one in the shown folder or below it.</summary>
    private bool InScope(Item item) => Folder is null || (item.Folder is { } f && f.IsOrIsUnder(Folder));

    private ItemRowVm? EnsureRow(Item item)
    {
        if (_rows.TryGetValue(item, out ItemRowVm? existing))
        {
            if (!InScope(item))
            {
                RemoveRow(existing); // moved out of the folder
                return null;
            }

            existing.Refresh();
            return existing;
        }

        if (!InScope(item))
        {
            return null;
        }

        ItemRowVm row = item switch
        {
            Issue issue => new IssueRowVm(this, issue),
            TaskItem task => new TaskRowVm(this, task),
            Note note => new NoteRowVm(this, note),
            _ => throw new NotSupportedException($"Unknown item type {item.GetType().Name}."),
        };
        if (row is TaskRowVm taskRow)
        {
            if (_collapseDone && taskRow.Model.Done)
            {
                _collapsed.Add(item.Id); // the default for a finished task; remembered like a toggle by the user from here on
            }

            if (_collapsed.Contains(item.Id))
            {
                taskRow.SetExpandedQuietly(false);
            }
        }

        _rows[item] = row;
        return row;
    }

    private void RemoveRow(ItemRowVm? row)
    {
        if (row is null)
        {
            return;
        }

        _rows.Remove(row.Model);
        if (_selected.Remove(row))
        {
            UpdateSelectionState();
        }
    }

    private ItemRowVm? FindRow(Item? item) => item is not null && _rows.TryGetValue(item, out ItemRowVm? row) ? row : null;

    /// <summary>Recomputes the visible, ordered rows. <paramref name="reset"/> replaces the collection (sort/filter changes); otherwise a minimal diff is applied so the ListView keeps its scroll position and selection.</summary>
    private void ApplyView(bool reset)
    {
        if (_restoring)
        {
            return;
        }

        var filter = new SearchMatcher(SearchQuery.Parse(FilterText));
        List<object> desired = Type switch
        {
            ListType.Tasks => BuildTaskRows(filter),
            ListType.Notes => BuildNoteRows(filter),
            _ => BuildFlatRows(filter),
        };
        int shown = desired.Count(r => r is ItemRowVm);

        if (reset)
        {
            Rows.Clear();
            foreach (object row in desired)
            {
                Rows.Add(row);
            }

            _selected.Clear();
            UpdateSelectionState();
        }
        else
        {
            CollectionSync.Reconcile(Rows, desired);
        }

        if (IsIssues)
        {
            // The board is kept in step even while the list is shown, so switching is instant.
            int cards = BuildKanban(filter, reset);
            if (ShowsKanban)
            {
                shown = cards;
            }
        }

        ShowsBoard = ShowsKanban && _rows.Count > 0;

        IsEmpty = _rows.Count == 0;
        IsFilteredEmpty = !IsEmpty && shown == 0;
        HasRows = shown > 0;
        CountText = shown == _rows.Count ? Plural(_rows.Count, Noun) : $"{Plural(_rows.Count, Noun)} · {shown} shown";
        ClosedCount = IsIssues ? _rows.Keys.OfType<Issue>().Count(i => i.Status == IssueStatus.Closed) : 0;
        StateCache[ScopePath] = new ViewState(SelectedSort.Key, FilterText, StatusFilterIndex, HideCompleted, _collapsed);
    }

    private List<object> BuildFlatRows(SearchMatcher filter)
    {
        IEnumerable<ItemRowVm> rows = _rows.Values.Where(r => r.Matches(filter));
        if (Type == ListType.Issues)
        {
            if (StatusFilterIndex > 0)
            {
                var status = (IssueStatus)(StatusFilterIndex - 1);
                rows = rows.Where(r => ((IssueRowVm)r).Model.Status == status);
            }
            else
            {
                rows = rows.Where(r => !r.Model.IsArchived);
            }
        }

        var list = rows.ToList();
        list.Sort(SelectedSort.Comparison);
        return list.Cast<object>().ToList();
    }

    /// <summary>
    /// Notes like a file-system folder: the sub-folders of the shown folder (or of the list's top
    /// level) first, by name, then the notes directly in it in the selected sort. A quick filter
    /// searches every note in scope (sub-folders included) and shows the hits flat, with their
    /// folder, so nothing stays hidden in a folder.
    /// </summary>
    private List<object> BuildNoteRows(SearchMatcher filter)
    {
        var all = _rows.Values.Cast<NoteRowVm>().ToList();
        if (FilterText.Trim().Length > 0)
        {
            var hits = all.Where(r => r.Matches(filter)).ToList();
            hits.Sort(SelectedSort.Comparison);
            hits.ForEach(r => r.ShowLocation(Folder));
            return hits.Cast<object>().ToList();
        }

        var result = new List<object>(all.Count);
        SyncFolderRows();
        result.AddRange(_folderRows);
        var here = all.Where(r => ReferenceEquals(r.Model.Folder, Folder)).ToList();
        here.Sort(SelectedSort.Comparison);
        here.ForEach(r => r.ShowLocation(Folder));
        result.AddRange(here);
        return result;
    }

    private readonly List<FolderRowVm> _folderRows = [];

    /// <summary>One row per sub-folder of the scope, by name; existing rows are kept so the ListView does not re-create them.</summary>
    private void SyncFolderRows()
    {
        IList<NoteFolder> folders = Folder?.Folders ?? List.Folders;
        var rows = new List<FolderRowVm>(folders.Count);
        foreach (NoteFolder folder in folders)
        {
            FolderRowVm row = _folderRows.FirstOrDefault(r => ReferenceEquals(r.Model, folder)) ?? new FolderRowVm(this, folder);
            row.Refresh();
            rows.Add(row);
        }

        _folderRows.Clear();
        _folderRows.AddRange(rows);
    }

    private List<object> BuildTaskRows(SearchMatcher filter)
    {
        var all = _rows.Values.Cast<TaskRowVm>().ToList();
        var milestones = all.Where(r => r.Model.IsMilestone).ToList();
        milestones.Sort(SelectedSort.Comparison);
        var children = milestones.ToDictionary(m => m.Id, _ => new List<TaskRowVm>());
        var unscheduled = new List<TaskRowVm>();
        foreach (TaskRowVm task in all.Where(r => !r.Model.IsMilestone))
        {
            if (task.Model.ParentId is { } parent && children.TryGetValue(parent, out List<TaskRowVm>? siblings))
            {
                siblings.Add(task);
            }
            else
            {
                unscheduled.Add(task);
            }
        }

        bool Visible(TaskRowVm r) => r.Matches(filter) && !(HideCompleted && r.Model.Done);

        var result = new List<object>(all.Count + 1);
        bool grouped = milestones.Count > 0;

        // Collapsed rows hide what is under them, except while the quick filter is on: a match must never be hidden.
        bool filtering = !string.IsNullOrWhiteSpace(FilterText);
        bool Open(TaskRowVm r) => r.IsExpanded || filtering;

        // A task is followed by the checkbox items of its body (hidden when done and completed ones are hidden,
        // or when the task is collapsed). Returns how many sub-tasks the task could show.
        int AddWithSubTasks(TaskRowVm task, bool indented)
        {
            task.SetIndent(indented);
            result.Add(task);
            int shown = 0;
            foreach (SubTaskRowVm sub in task.SubTasks)
            {
                if (!(HideCompleted && sub.Done))
                {
                    shown++;
                    if (Open(task))
                    {
                        sub.SetIndent(indented);
                        result.Add(sub);
                    }
                }
            }

            return shown;
        }

        void AddTask(TaskRowVm task, bool indented) => task.SetExpander(AddWithSubTasks(task, indented) > 0);

        foreach (TaskRowVm milestone in milestones)
        {
            List<TaskRowVm> kids = children[milestone.Id];
            milestone.SetProgress(kids.Count(k => k.Model.Done), kids.Count);

            var visibleKids = kids.Where(Visible).ToList();
            if (!Visible(milestone) && visibleKids.Count == 0)
            {
                continue;
            }

            visibleKids.Sort(SelectedSort.Comparison);
            int subTasks = AddWithSubTasks(milestone, false);
            milestone.SetExpander(subTasks > 0 || visibleKids.Count > 0);
            if (Open(milestone))
            {
                foreach (TaskRowVm kid in visibleKids)
                {
                    AddTask(kid, true);
                }
            }
        }

        var visibleUnscheduled = unscheduled.Where(Visible).ToList();
        if (visibleUnscheduled.Count > 0)
        {
            visibleUnscheduled.Sort(SelectedSort.Comparison);
            if (grouped)
            {
                _unscheduled.SetCounts(unscheduled.Count(t => t.Model.Done), unscheduled.Count);
                result.Add(_unscheduled);
            }

            foreach (TaskRowVm task in visibleUnscheduled)
            {
                AddTask(task, grouped);
            }
        }

        return result;
    }

    /// <summary>A row was collapsed or expanded by the user: remember it and hide / show what is under it.</summary>
    internal void OnExpandedChanged(TaskRowVm row)
    {
        if (row.IsExpanded)
        {
            _collapsed.Remove(row.Id);
        }
        else
        {
            _collapsed.Add(row.Id);
        }

        ApplyView(reset: false);
    }

    /// <summary>Collapses every milestone and task that has rows under it.</summary>
    [RelayCommand]
    private void CollapseAll() => SetAllExpanded(false);

    /// <summary>Expands every collapsed row.</summary>
    [RelayCommand]
    private void ExpandAll() => SetAllExpanded(true);

    private void SetAllExpanded(bool expanded)
    {
        _collapsed.Clear();
        foreach (TaskRowVm row in _rows.Values.OfType<TaskRowVm>())
        {
            bool open = expanded || !row.CanExpand; // a row with nothing under it stays open, so it shows what it gets later
            row.SetExpandedQuietly(open);
            if (!open)
            {
                _collapsed.Add(row.Id);
            }
        }

        ApplyView(reset: false);
    }

    partial void OnFilterTextChanged(string value) => ApplyView(reset: true);

    partial void OnSelectedSortChanged(SortOption value)
    {
        if (value is not null)
        {
            ApplyView(reset: true);
        }
    }

    partial void OnStatusFilterIndexChanged(int value) => ApplyView(reset: true);

    partial void OnHideCompletedChanged(bool value) => ApplyView(reset: true);

    private void RestoreState()
    {
        if (!StateCache.TryGetValue(ScopePath, out ViewState? state))
        {
            return;
        }

        _collapseDone = false;
        _restoring = true;
        try
        {
            SelectedSort = SortOptions.FirstOrDefault(o => o.Key == state.SortKey) ?? SortOptions[0];
            FilterText = state.Filter;
            StatusFilterIndex = state.StatusFilter;
            HideCompleted = state.HideCompleted;
            _collapsed.UnionWith(state.Collapsed);
        }
        finally
        {
            _restoring = false;
        }
    }

    private static IReadOnlyList<SortOption> BuildSortOptions(ListType type)
    {
        static int Manual(ItemRowVm a, ItemRowVm b)
        {
            int c = a.Model.Order.CompareTo(b.Model.Order);
            return c != 0 ? c : a.Id.CompareTo(b.Id);
        }

        static int Title(ItemRowVm a, ItemRowVm b)
        {
            int c = string.Compare(a.Model.Title, b.Model.Title, StringComparison.CurrentCultureIgnoreCase);
            return c != 0 ? c : a.Id.CompareTo(b.Id);
        }

        static int Updated(ItemRowVm a, ItemRowVm b)
        {
            int c = b.Model.Updated.CompareTo(a.Model.Updated);
            return c != 0 ? c : Manual(a, b);
        }

        static int PriorityDesc(ItemRowVm a, ItemRowVm b) => PriorityOf(b).CompareTo(PriorityOf(a));

        static Priority PriorityOf(ItemRowVm r) => r.Model switch
        {
            Issue i => i.Priority,
            TaskItem t => t.Priority,
            _ => Priority.Medium,
        };

        switch (type)
        {
            case ListType.Issues:
                static int IssueDefault(ItemRowVm a, ItemRowVm b)
                {
                    var x = (Issue)a.Model;
                    var y = (Issue)b.Model;
                    int c = x.IsClosed.CompareTo(y.IsClosed);
                    if (c != 0)
                    {
                        return c;
                    }

                    c = y.Priority.CompareTo(x.Priority);
                    return c != 0 ? c : Updated(a, b);
                }

                return
                [
                    new SortOption("default", "Open first", IssueDefault),
                    new SortOption("priority", "Priority", (a, b) => PriorityDesc(a, b) is var c && c != 0 ? c : IssueDefault(a, b)),
                    new SortOption("updated", "Recently updated", Updated),
                    new SortOption("title", "Title", Title),
                    new SortOption("number", "Number", (a, b) => a.Id.CompareTo(b.Id)),
                    new SortOption("manual", "Manual order", Manual),
                ];

            case ListType.Tasks:
                static int Due(ItemRowVm a, ItemRowVm b)
                {
                    DateOnly? x = ((TaskItem)a.Model).Due;
                    DateOnly? y = ((TaskItem)b.Model).Due;
                    if (x is null || y is null)
                    {
                        return x is null ? (y is null ? Manual(a, b) : 1) : -1;
                    }

                    int c = x.Value.CompareTo(y.Value);
                    return c != 0 ? c : Manual(a, b);
                }

                return
                [
                    new SortOption("manual", "Manual order", Manual),
                    new SortOption("due", "Due date", Due),
                    new SortOption("priority", "Priority", (a, b) => PriorityDesc(a, b) is var c && c != 0 ? c : Manual(a, b)),
                    new SortOption("title", "Title", Title),
                    new SortOption("updated", "Recently updated", Updated),
                ];

            default:
                return
                [
                    new SortOption("updated", "Recently updated", Updated),
                    new SortOption("title", "Title", Title),
                    new SortOption("created", "Recently created", (a, b) => b.Model.Created.CompareTo(a.Model.Created) is var c && c != 0 ? c : Manual(a, b)),
                    new SortOption("manual", "Manual order", Manual),
                ];
        }
    }
}
