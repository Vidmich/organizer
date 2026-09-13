using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.Core;
using Organizer.Core.Model;
using Organizer.Core.Search;
using Organizer.Core.Settings;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>Row + target of a "Set milestone" request coming from a row's context menu.</summary>
public sealed record MilestoneAssignment(TaskRowVm Task, TaskRowVm? Milestone);

/// <summary>
/// One entry of the bulk "Labels" / "Tags" menus: a label (tag) known in the project and how many
/// of the selected rows carry it. Toggling it adds the chip to every selected row unless all of
/// them already have it, in which case it is removed from all.
/// </summary>
public sealed record ChipOption(string Name, int Count, int Total)
{
    public bool All => Count == Total;

    /// <summary>Menu text: the name, with "2 of 5" appended when only some rows carry it.</summary>
    public string Text => Count == 0 || All ? Name : $"{Name}  ({Count} of {Total})";
}

/// <summary>What the list page shows: a list, or one folder of a notes list (its sub-folders and notes).</summary>
public sealed record ListScope(ItemList List, NoteFolder? Folder = null)
{
    public static ListScope Of(object target) => target switch
    {
        ItemList list => new ListScope(list),
        NoteFolder folder => new ListScope(folder.List, folder),
        _ => throw new ArgumentException($"Cannot show {target?.GetType().Name ?? "null"} on the list page.", nameof(target)),
    };
}

/// <summary>
/// Where a drag hovers over the rows: an insertion point (<see cref="Index"/> into
/// <see cref="ListPageViewModel.Rows"/>, 0 … Count) or, with <see cref="Into"/> set, a row to drop
/// onto (a milestone, a folder or the "Unscheduled" header).
/// </summary>
public sealed record RowDrop(int Index, object? Into = null);

/// <summary>
/// View model of <see cref="Views.ListPage"/>: the rows of one <see cref="ItemList"/> — or of one
/// folder of a notes list, like a file-system folder: its sub-folders first, then its notes —
/// filtered and sorted for display, the selection, and the inline/bulk edit commands. Listens to
/// the repository so external edits show up live; disposed when the page is navigated away from.
/// </summary>
public sealed partial class ListPageViewModel : ObservableObject, IDisposable
{
    /// <summary>Sort/filter choices per list / folder, kept for the session so switching and coming back feels stable.</summary>
    private static readonly Dictionary<string, ViewState> StateCache = new(PathGuard.PathComparer);

    private readonly MainViewModel _owner;
    private readonly IDialogService _dialogs;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<ListPageViewModel> _logger;
    private readonly IOrganizerRepository? _repository;
    private readonly Dictionary<Item, ItemRowVm> _rows = new(ReferenceEqualityComparer.Instance);
    private readonly TaskGroupHeaderVm _unscheduled = new();
    private readonly List<ItemRowVm> _selected = [];

    /// <summary>Ids of the collapsed task rows (kept in <see cref="StateCache"/>, so they survive navigating away and back).</summary>
    private readonly HashSet<int> _collapsed = [];
    /// <summary>True while no view state was remembered for this list yet: done tasks then start collapsed.</summary>
    private bool _collapseDone = true;
    private bool _restoring;
    private bool _disposed;

    public ListPageViewModel(
        ListScope scope,
        MainViewModel owner,
        IWorkspaceService workspace,
        IDialogService dialogs,
        ISettingsService settings,
        IUiDispatcher dispatcher,
        ILogger<ListPageViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(scope);
        List = scope.List;
        Folder = scope.Folder;
        _owner = owner;
        _dialogs = dialogs;
        _settings = settings;
        _dispatcher = dispatcher;
        _logger = logger;
        _repository = workspace.Repository;

        Type = List.Type;
        Glyph = Folder is null ? TreeGlyphs.ForList(List.Type) : TreeGlyphs.NoteFolder;
        SortOptions = BuildSortOptions(List.Type);
        _restoring = true; // the default sort must not run ApplyView yet: that would overwrite the remembered view state before RestoreState reads it
        SelectedSort = SortOptions[0];
        _restoring = false;
        RefreshHeader();
        InitializeKanban();

        RestoreState();
        LoadRows();
        ApplyView(reset: true);

        if (_repository is not null)
        {
            _repository.Changed += OnRepositoryChanged;
        }
    }

    // ----- identity -----------------------------------------------------------------------------

    public ItemList List { get; }

    /// <summary>The folder shown, or null for the list itself (its top level).</summary>
    public NoteFolder? Folder { get; }

    public bool IsFolder => Folder is not null;

    /// <summary>Key of the sort/filter state: the folder's or the list's path.</summary>
    private string ScopePath => Folder?.Path ?? List.Path;

    public ListType Type { get; }

    public string Glyph { get; }

    public bool IsIssues => Type == ListType.Issues;

    public bool IsTasks => Type == ListType.Tasks;

    public bool IsNotes => Type == ListType.Notes;

    public string TypeName => Folder is not null ? "Folder" : Type switch
    {
        ListType.Issues => "Issues",
        ListType.Tasks => "Tasks",
        _ => "Notes",
    };

    /// <summary>Singular noun for dialogs and buttons ("issue", "task", "note").</summary>
    public string Noun => Type switch
    {
        ListType.Issues => "issue",
        ListType.Tasks => "task",
        _ => "note",
    };

    public string NewItemText => $"New {Noun}";

    public string EmptyTitle => Folder is null ? $"No {Noun}s yet" : "This folder is empty";

    public string EmptyButtonText => $"Create first {Noun}";

    /// <summary>The folder's description (from its _folder.md); empty for a list.</summary>
    [ObservableProperty]
    public partial string Description { get; set; } = "";

    [ObservableProperty]
    public partial bool HasDescription { get; set; }

    /// <summary>"Created 12 Mar" for a folder; empty for a list.</summary>
    [ObservableProperty]
    public partial string FolderInfoText { get; set; } = "";

    /// <summary>Header: name, breadcrumb and folder details from the model.</summary>
    private void RefreshHeader()
    {
        Name = Folder?.Name ?? List.Name;
        Subtitle = Folder is null
            ? List.Project.Name
            : string.Join(" / ", new[] { List.Project.Name, List.Name }.Concat(Folder.Ancestors().Reverse().Select(f => f.Name)));
        Description = Folder?.Description.Trim() ?? "";
        HasDescription = Description.Length > 0;
        FolderInfoText = Folder is { Created: var created } && created != default ? $"Created {ListOptions.Relative(created)}" : "";
    }

    public IReadOnlyList<StatusOption> Statuses => ListOptions.Statuses;

    public IReadOnlyList<PriorityOption> Priorities => ListOptions.Priorities;

    // ----- header state -------------------------------------------------------------------------

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Subtitle { get; set; }

    [ObservableProperty]
    public partial string CountText { get; set; } = "";

    /// <summary>How many issues of the list have status closed: what "Archive closed" would put away.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanArchiveClosed))]
    [NotifyPropertyChangedFor(nameof(ArchiveClosedToolTip))]
    [NotifyCanExecuteChangedFor(nameof(ArchiveClosedCommand))]
    public partial int ClosedCount { get; set; }

    public bool CanArchiveClosed => ClosedCount > 0;

    public string ArchiveClosedToolTip => ClosedCount == 0 ? "No closed issues to archive" : $"Archive the {Plural(ClosedCount, "closed issue")}";

    [ObservableProperty]
    public partial string FilterText { get; set; } = "";

    public IReadOnlyList<SortOption> SortOptions { get; }

    [ObservableProperty]
    public partial SortOption SelectedSort { get; set; }

    /// <summary>True when the rows follow the manual order, the only sort in which dropping between rows reorders.</summary>
    public bool IsManualSort => SelectedSort?.Key == "manual";

    /// <summary>
    /// Issues: 0 = All, then one per <see cref="IssueStatus"/> in enum order. "All" leaves archived
    /// issues out; they only show under their own entry (the last one).
    /// </summary>
    [ObservableProperty]
    public partial int StatusFilterIndex { get; set; }

    /// <summary>Tasks: hide rows whose task is done.</summary>
    [ObservableProperty]
    public partial bool HideCompleted { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsFilteredEmpty { get; set; }

    [ObservableProperty]
    public partial bool HasRows { get; set; }

    // ----- rows & selection ---------------------------------------------------------------------

    /// <summary>What the ListView shows: <see cref="ItemRowVm"/>s plus, for tasks, one <see cref="TaskGroupHeaderVm"/>.</summary>
    public ObservableCollection<object> Rows { get; } = [];

    [ObservableProperty]
    public partial int SelectedCount { get; set; }

    [ObservableProperty]
    public partial bool HasSelection { get; set; }

    [ObservableProperty]
    public partial string SelectionText { get; set; } = "";

    /// <summary>Selected rows that are tasks (not milestones); the "Set milestone" bulk action applies to these.</summary>
    [ObservableProperty]
    public partial bool CanAssignMilestone { get; set; }

    /// <summary>Milestones of a task list, for the "Set milestone" menus.</summary>
    public IReadOnlyList<TaskRowVm> Milestones =>
        _rows.Values.OfType<TaskRowVm>().Where(r => r.Model.IsMilestone).OrderBy(r => r.Model.Order).ThenBy(r => r.Id).ToArray();

    /// <summary>Raised when the page should clear the ListView selection.</summary>
    public event EventHandler? SelectionClearRequested;

    /// <summary>Called by the page whenever the ListView selection changes.</summary>
    public void SetSelection(IEnumerable<ItemRowVm> rows)
    {
        _selected.Clear();
        _selected.AddRange(rows);
        UpdateSelectionState();
    }

    private void UpdateSelectionState()
    {
        SelectedCount = _selected.Count;
        HasSelection = SelectedCount > 0;
        SelectionText = SelectedCount == 1 ? "1 selected" : $"{SelectedCount} selected";
        CanAssignMilestone = _selected.OfType<TaskRowVm>().Any(r => !r.Model.IsMilestone);
    }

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
            Reconcile(Rows, desired);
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

    /// <summary>Turns <see cref="Rows"/> into <paramref name="desired"/> with removes, moves and inserts only.</summary>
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

    // ----- repository events --------------------------------------------------------------------

    private void OnRepositoryChanged(object? sender, RepositoryChangedEventArgs e) => _dispatcher.Post(() =>
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            ApplyChange(e);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Applying repository change {Change} to list '{List}' failed", e, List);
        }
    });

    private void ApplyChange(RepositoryChangedEventArgs e)
    {
        bool mine = ReferenceEquals(e.List, List);
        switch (e.Kind)
        {
            case ChangeKind.ListRenamed when mine:
            case ChangeKind.ListMoved when mine:
            case ChangeKind.ProjectRenamed when ReferenceEquals(e.Project, List.Project):
                RefreshHeader();
                return;

            case ChangeKind.FolderAdded when mine:
            case ChangeKind.FolderRenamed when mine:
            case ChangeKind.FolderMoved when mine:
            case ChangeKind.FolderRemoved when mine:
            case ChangeKind.FolderChanged when mine:
                // A removed folder that is (or holds) the shown one: the tree drops the node and navigates away.
                RefreshHeader();
                LoadRows();
                break;

            case ChangeKind.ItemAdded when mine:
                EnsureRow(e.Item!);
                break;

            case ChangeKind.ItemChanged when mine:
                if (e.PreviousItem is not null && !ReferenceEquals(e.PreviousItem, e.Item) && FindRow(e.PreviousItem) is { } replaced)
                {
                    _rows.Remove(e.PreviousItem);
                    _rows[e.Item!] = replaced;
                    replaced.Attach(e.Item!);
                    if (!InScope(e.Item!))
                    {
                        RemoveRow(replaced); // the file moved to another folder on disk
                    }
                }
                else
                {
                    EnsureRow(e.Item!);
                }

                break;

            case ChangeKind.ItemRemoved when mine:
                RemoveRow(FindRow(e.Item));
                break;

            case ChangeKind.ItemMoved:
                if (ReferenceEquals(e.PreviousList, List))
                {
                    RemoveRow(FindRow(e.PreviousItem));
                }

                if (mine)
                {
                    EnsureRow(e.Item!);
                }
                else if (!ReferenceEquals(e.PreviousList, List))
                {
                    return;
                }

                break;

            case ChangeKind.ItemsReordered when mine:
                break;

            case ChangeKind.StructureChanged when mine || (e.List is null && ReferenceEquals(e.Project, List.Project) && List.Project.Lists.Contains(List)):
                LoadRows();
                break;

            default:
                // Reset, or another list's change: the tree re-navigates when this list is affected.
                return;
        }

        ApplyView(reset: false);
    }

    // ----- commands -----------------------------------------------------------------------------

    /// <summary>"New task" / "New issue" / "New note"; a task starts next to the selection (see <see cref="CurrentParentId"/>), a note in the shown folder.</summary>
    [RelayCommand]
    private Task NewItem()
    {
        Item template = Item.CreateFor(Type);
        if (template.CanBeNested)
        {
            template.ParentId = CurrentParentId;
        }

        template.Folder = Folder;
        return CreateAsync(template, Noun);
    }

    /// <summary>
    /// Where a new task goes by default: into the selected milestone, or next to the selected
    /// task (its milestone); null (unscheduled) when nothing is selected.
    /// </summary>
    private int? CurrentParentId => _selected.FirstOrDefault() switch
    {
        TaskRowVm { Model.IsMilestone: true } milestone => milestone.Id,
        { } row => ParentOf(row.Model),
        null => null,
    };

    /// <summary>"New folder": asks for a name and creates a sub-folder of the shown folder / list (notes lists only).</summary>
    [RelayCommand]
    private Task NewFolder() => RunAsync("Create folder", () => _owner.CreateFolderAsync(List, Folder));

    /// <summary>"New note inside" / "New folder inside" on a folder row.</summary>
    [RelayCommand]
    private Task NewNoteIn(FolderRowVm? row) => row is null ? Task.CompletedTask : CreateAsync(new Note { Folder = row.Model }, Noun);

    [RelayCommand]
    private Task NewFolderIn(FolderRowVm? row) => row is null ? Task.CompletedTask : RunAsync("Create folder", () => _owner.CreateFolderAsync(List, row.Model));

    /// <summary>Opens a folder row: shows the folder's page (through the tree selection).</summary>
    [RelayCommand]
    private void OpenFolder(FolderRowVm? row)
    {
        if (row is not null)
        {
            _owner.RequestContentFocus();
            _owner.ShowFolder(row.Model);
        }
    }

    /// <summary>Renames a folder row (dialog; the tree offers inline renaming).</summary>
    [RelayCommand]
    private Task RenameFolder(FolderRowVm? row) => RunAsync("Rename folder", async () =>
    {
        if (row is null)
        {
            return;
        }

        IOrganizerRepository repo = RequireRepository();
        NoteFolder folder = row.Model;
        IList<NoteFolder> siblings = folder.Parent?.Folders ?? List.Folders;
        string? name = await _dialogs.PromptAsync("Rename folder", "Name", folder.Name, primaryText: "Rename", validate: text =>
            string.IsNullOrWhiteSpace(text) ? "Enter a name."
            : siblings.Any(f => !ReferenceEquals(f, folder) && f.Name.Equals(SlugHelper.ToFolderName(text), StringComparison.OrdinalIgnoreCase)) ? $"A folder named '{SlugHelper.ToFolderName(text)}' already exists here."
            : null);
        if (name is not null)
        {
            await repo.RenameFolderAsync(folder, name);
        }
    });

    /// <summary>Deletes a folder row with everything in it (after confirmation).</summary>
    [RelayCommand]
    private Task DeleteFolder(FolderRowVm? row) => RunAsync("Delete folder", async () =>
    {
        if (row is null)
        {
            return;
        }

        if (!await _dialogs.ConfirmAsync($"Delete folder '{row.Name}'?", $"The folder with its {row.ContentsText} will be moved to the Recycle Bin.", "Delete", destructive: true))
        {
            return;
        }

        await RequireRepository().DeleteFolderAsync(row.Model);
    });

    [RelayCommand]
    private void ShowFolderInExplorer(FolderRowVm? row) => Run("Open folder", () =>
    {
        if (row is not null)
        {
            ShellLauncher.OpenFolder(row.FolderPath);
        }
    });

    /// <summary>Moves the selected notes (or the row) to the shown folder's parent (the list's top level for a top-level folder).</summary>
    [RelayCommand]
    private Task MoveUp(ItemRowVm? row)
    {
        if (Folder is null)
        {
            return Task.CompletedTask;
        }

        var items = Targets(row).Select(r => r.Model).Where(i => ReferenceEquals(i.Folder, Folder)).ToList();
        return items.Count == 0 ? Task.CompletedTask : _owner.AssignFolderAsync(items, Folder.Parent);
    }

    /// <summary>Text of the "Move up" menu entry: "Move to 'Recipes'" or "Move to the top level".</summary>
    public string MoveUpText => Folder?.Parent is { } parent ? $"Move to '{parent.Name}'" : "Move to the top level";

    [RelayCommand]
    private Task NewMilestone() => CreateAsync(new TaskItem { IsMilestone = true }, "milestone");

    /// <summary>Opens the editor for a new item; the page is left, the item shows up here once it is saved.</summary>
    private Task CreateAsync(Item template, string noun) => RunAsync($"Create {noun}", () => _owner.StartDraftAsync(List, template));

    /// <summary>Enter / double-click: selects the item in the tree, which opens its page (an archived issue opens without a node).</summary>
    [RelayCommand]
    private void Open(ItemRowVm? row)
    {
        row ??= _selected.FirstOrDefault();
        _owner.RequestContentFocus();
        if (row is not null)
        {
            _owner.OpenItem(row.Model);
        }
    }

    /// <summary>Deletes <paramref name="row"/>, or the whole selection when the row is part of it (or null).</summary>
    [RelayCommand]
    private Task Delete(ItemRowVm? row) => RunAsync("Delete", async () =>
    {
        List<ItemRowVm> targets = Targets(row);
        if (targets.Count == 0)
        {
            return;
        }

        string title = targets.Count == 1 ? $"Delete '{targets[0].Title}'?" : $"Delete {targets.Count} {Noun}s?";
        string message = targets.Count == 1 ? "The file will be moved to the Recycle Bin." : "The files will be moved to the Recycle Bin.";
        if (targets.Any(t => t is TaskRowVm { Model.IsMilestone: true }))
        {
            message += " Tasks assigned to a deleted milestone become unscheduled.";
        }

        if (!await _dialogs.ConfirmAsync(title, message, "Delete", destructive: true))
        {
            return;
        }

        IOrganizerRepository repo = RequireRepository();
        foreach (ItemRowVm target in targets)
        {
            await repo.DeleteItemAsync(target.Model);
            RemoveRow(target);
        }

        ApplyView(reset: false);
    });

    [RelayCommand]
    private void CopyLink(ItemRowVm? row) => Run("Copy link", () =>
    {
        if (row is not null)
        {
            ShellLauncher.CopyText(row.Link);
            _owner.ShowMessage(InfoBarSeverity.Success, "Link copied", row.Link);
        }
    });

    [RelayCommand]
    private void OpenFile(ItemRowVm? row) => Run("Open file", () =>
    {
        if (row is not null && row.FilePath.Length > 0)
        {
            ShellLauncher.OpenFile(row.FilePath);
        }
    });

    [RelayCommand]
    private void ShowInExplorer(ItemRowVm? row) => Run("Show in Explorer", () =>
    {
        if (row is not null && row.FilePath.Length > 0)
        {
            ShellLauncher.RevealInExplorer(row.FilePath);
        }
    });

    /// <summary>Bulk: sets the status of every selected issue. Parameter is the enum member name.</summary>
    [RelayCommand]
    private Task SetStatus(string? status) => BulkAsync("Change status", _selected.OfType<IssueRowVm>(), row =>
    {
        if (Enum.TryParse(status, ignoreCase: true, out IssueStatus value))
        {
            row.Model.Status = value;
        }
    });

    /// <summary>Bulk: sets the priority of every selected issue or task.</summary>
    [RelayCommand]
    private Task SetPriority(string? priority) => BulkAsync("Change priority", _selected, row =>
    {
        if (!Enum.TryParse(priority, ignoreCase: true, out Priority value))
        {
            return;
        }

        switch (row.Model)
        {
            case Issue issue:
                issue.Priority = value;
                break;
            case TaskItem task:
                task.Priority = value;
                break;
        }
    });

    /// <summary>Bulk: archives the selected issues (status archived: they leave the tree and the "All" view).</summary>
    [RelayCommand]
    private Task Archive() => SetStatus(nameof(IssueStatus.Archived));

    /// <summary>Header button: archives every issue of the list with status closed (resolved ones stay), whether shown or not.</summary>
    [RelayCommand(CanExecute = nameof(CanArchiveClosed))]
    private async Task ArchiveClosed()
    {
        List<IssueRowVm> closed = _rows.Values.OfType<IssueRowVm>().Where(r => r.Model.Status == IssueStatus.Closed).ToList();
        if (closed.Count == 0)
        {
            return;
        }

        await BulkAsync("Archive closed", closed, row => row.Model.Status = IssueStatus.Archived);
        _owner.ShowMessage(InfoBarSeverity.Success, "Archived", $"{Plural(closed.Count, "closed issue")} archived.");
    }

    /// <summary>The labels of the project's issues, with how many of the selected issues carry each. For the bulk "Labels" menu.</summary>
    public IReadOnlyList<ChipOption> LabelOptions() =>
        ChipOptions(ProjectItems().OfType<Issue>().SelectMany(i => i.Labels), SelectedIssues.Select(r => r.Model.Labels));

    /// <summary>The tags used anywhere in the project, with how many of the selected rows carry each. For the bulk "Tags" menu.</summary>
    public IReadOnlyList<ChipOption> TagOptions() =>
        ChipOptions(ProjectItems().SelectMany(i => i.Tags), _selected.Select(r => r.Model.Tags));

    /// <summary>Bulk: adds <paramref name="label"/> to every selected issue, or removes it when they all carry it.</summary>
    [RelayCommand]
    private Task ToggleLabel(string? label) => ToggleChipAsync("Change labels", label, SelectedIssues, r => r.Model.Labels);

    /// <summary>Bulk: adds <paramref name="tag"/> to every selected row, or removes it when they all carry it.</summary>
    [RelayCommand]
    private Task ToggleTag(string? tag) => ToggleChipAsync("Change tags", tag, _selected, r => r.Model.Tags);

    /// <summary>Bulk: asks for a label and adds it to every selected issue.</summary>
    [RelayCommand]
    private Task AddLabel() => AddChipAsync("Add label", "Label", SelectedIssues, r => r.Model.Labels);

    /// <summary>Bulk: asks for a tag and adds it to every selected row.</summary>
    [RelayCommand]
    private Task AddTag() => AddChipAsync("Add tag", "Tag", _selected, r => r.Model.Tags);

    private IEnumerable<IssueRowVm> SelectedIssues => _selected.OfType<IssueRowVm>();

    private IEnumerable<Item> ProjectItems() => List.Project.Lists.SelectMany(l => l.Items);

    private static IReadOnlyList<ChipOption> ChipOptions(IEnumerable<string> pool, IEnumerable<IList<string>> selected)
    {
        List<IList<string>> rows = selected.ToList();
        return pool
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase)
            .Select(name => new ChipOption(name, rows.Count(chips => chips.Contains(name, StringComparer.OrdinalIgnoreCase)), rows.Count))
            .ToList();
    }

    private Task ToggleChipAsync<TRow>(string action, string? name, IEnumerable<TRow> rows, Func<TRow, IList<string>> chipsOf) where TRow : ItemRowVm
    {
        List<TRow> targets = rows.ToList();
        if (string.IsNullOrWhiteSpace(name) || targets.Count == 0)
        {
            return Task.CompletedTask;
        }

        bool remove = targets.All(r => chipsOf(r).Contains(name, StringComparer.OrdinalIgnoreCase));
        return BulkAsync(action, targets.Where(r => chipsOf(r).Contains(name, StringComparer.OrdinalIgnoreCase) == remove), row =>
        {
            IList<string> chips = chipsOf(row);
            if (remove)
            {
                for (int i = chips.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(chips[i], name, StringComparison.OrdinalIgnoreCase))
                    {
                        chips.RemoveAt(i);
                    }
                }
            }
            else
            {
                chips.Add(name);
            }
        });
    }

    private async Task AddChipAsync<TRow>(string action, string label, IEnumerable<TRow> rows, Func<TRow, IList<string>> chipsOf) where TRow : ItemRowVm
    {
        List<TRow> targets = rows.ToList();
        if (targets.Count == 0)
        {
            return;
        }

        string? name = await _dialogs.PromptAsync(action, label, primaryText: "Add", validate: text =>
            string.IsNullOrWhiteSpace(text) ? "Enter a name." : null);
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        await BulkAsync(action, targets.Where(r => !chipsOf(r).Contains(name, StringComparer.OrdinalIgnoreCase)), row => chipsOf(row).Add(name));
    }

    [RelayCommand]
    private Task MarkDone() => BulkAsync("Mark done", _selected.OfType<TaskRowVm>().Where(r => !r.Model.Done && r.CanToggleDone), row => row.Model.Done = true);

    [RelayCommand]
    private Task MarkNotDone() => BulkAsync("Mark not done", _selected.OfType<TaskRowVm>().Where(r => r.Model.Done && r.CanToggleDone), row => row.Model.Done = false);

    /// <summary>Bulk: assigns the selected tasks to <paramref name="milestone"/> (null = unscheduled).</summary>
    [RelayCommand]
    private Task SetMilestone(TaskRowVm? milestone) => AssignMilestoneAsync(_selected.OfType<TaskRowVm>(), milestone);

    /// <summary>Row menu: assigns one task (or the selection containing it) to a milestone.</summary>
    [RelayCommand]
    private Task SetRowMilestone(MilestoneAssignment? request) =>
        request is null ? Task.CompletedTask : AssignMilestoneAsync(Targets(request.Task).OfType<TaskRowVm>(), request.Milestone);

    private Task AssignMilestoneAsync(IEnumerable<TaskRowVm> tasks, TaskRowVm? milestone) =>
        BulkAsync("Set milestone", tasks.Where(t => !t.Model.IsMilestone && t.Model.ParentId != milestone?.Id), row => row.Model.ParentId = milestone?.Id);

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
