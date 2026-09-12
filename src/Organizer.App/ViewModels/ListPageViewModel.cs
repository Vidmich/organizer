using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.Core.Model;
using Organizer.Core.Search;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>Row + target of a "Set milestone" request coming from a row's context menu.</summary>
public sealed record MilestoneAssignment(TaskRowVm Task, TaskRowVm? Milestone);

/// <summary>
/// Where a drag hovers over the rows: an insertion point (<see cref="Index"/> into
/// <see cref="ListPageViewModel.Rows"/>, 0 … Count) or, with <see cref="Into"/> set, a row to drop
/// onto (a milestone, a note or the "Unscheduled" header).
/// </summary>
public sealed record RowDrop(int Index, object? Into = null);

/// <summary>
/// View model of <see cref="Views.ListPage"/>: the rows of one <see cref="ItemList"/> filtered and
/// sorted for display, the selection, and the inline/bulk edit commands. Listens to the repository
/// so external edits show up live; disposed when the page is navigated away from.
/// </summary>
public sealed partial class ListPageViewModel : ObservableObject, IDisposable
{
    /// <summary>Sort/filter choices per list folder, kept for the session so switching lists and back feels stable.</summary>
    private static readonly Dictionary<string, ViewState> StateCache = new(PathGuard.PathComparer);

    private readonly MainViewModel _owner;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<ListPageViewModel> _logger;
    private readonly IOrganizerRepository? _repository;
    private readonly Dictionary<Item, ItemRowVm> _rows = new(ReferenceEqualityComparer.Instance);
    private readonly TaskGroupHeaderVm _unscheduled = new();
    private readonly List<ItemRowVm> _selected = [];
    private bool _restoring;
    private bool _disposed;

    public ListPageViewModel(
        ItemList list,
        MainViewModel owner,
        IWorkspaceService workspace,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        ILogger<ListPageViewModel> logger)
    {
        List = list ?? throw new ArgumentNullException(nameof(list));
        _owner = owner;
        _dialogs = dialogs;
        _dispatcher = dispatcher;
        _logger = logger;
        _repository = workspace.Repository;

        Type = list.Type;
        Glyph = TreeGlyphs.ForList(list.Type);
        SortOptions = BuildSortOptions(list.Type);
        SelectedSort = SortOptions[0];
        Name = list.Name;
        Subtitle = list.Project.Name;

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

    public ListType Type { get; }

    public string Glyph { get; }

    public bool IsIssues => Type == ListType.Issues;

    public bool IsTasks => Type == ListType.Tasks;

    public bool IsNotes => Type == ListType.Notes;

    public string TypeName => Type switch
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

    public string EmptyTitle => $"No {Noun}s yet";

    public string EmptyButtonText => $"Create first {Noun}";

    public IReadOnlyList<StatusOption> Statuses => ListOptions.Statuses;

    public IReadOnlyList<PriorityOption> Priorities => ListOptions.Priorities;

    // ----- header state -------------------------------------------------------------------------

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Subtitle { get; set; }

    [ObservableProperty]
    public partial string CountText { get; set; } = "";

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

    private void LoadRows()
    {
        var alive = new HashSet<Item>(List.Items, ReferenceEqualityComparer.Instance);
        foreach (Item stale in _rows.Keys.Where(k => !alive.Contains(k)).ToArray())
        {
            RemoveRow(_rows[stale]);
        }

        foreach (Item item in List.Items)
        {
            EnsureRow(item);
        }
    }

    private ItemRowVm EnsureRow(Item item)
    {
        if (_rows.TryGetValue(item, out ItemRowVm? existing))
        {
            existing.Refresh();
            return existing;
        }

        ItemRowVm row = item switch
        {
            Issue issue => new IssueRowVm(this, issue),
            TaskItem task => new TaskRowVm(this, task),
            Note note => new NoteRowVm(this, note),
            _ => throw new NotSupportedException($"Unknown item type {item.GetType().Name}."),
        };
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
            Reconcile(desired);
        }

        IsEmpty = _rows.Count == 0;
        IsFilteredEmpty = !IsEmpty && shown == 0;
        HasRows = shown > 0;
        CountText = shown == _rows.Count ? Plural(_rows.Count, Noun) : $"{Plural(_rows.Count, Noun)} · {shown} shown";
        StateCache[List.Path] = new ViewState(SelectedSort.Key, FilterText, StatusFilterIndex, HideCompleted);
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
    /// Notes as a tree: each note is followed by its sub-notes (indented), every level in the
    /// selected sort. A quick filter shows the matching notes flat instead, so a hit is never
    /// hidden under a parent that does not match.
    /// </summary>
    private List<object> BuildNoteRows(SearchMatcher filter)
    {
        var all = _rows.Values.Cast<NoteRowVm>().ToList();
        if (FilterText.Trim().Length > 0)
        {
            var hits = all.Where(r => r.Matches(filter)).ToList();
            hits.Sort(SelectedSort.Comparison);
            hits.ForEach(r => r.SetDepth(0));
            return hits.Cast<object>().ToList();
        }

        var children = new Dictionary<int, List<NoteRowVm>>();
        var top = new List<NoteRowVm>();
        foreach (NoteRowVm note in all)
        {
            if (ItemTree.ParentOf(List, note.Model) is { } parent)
            {
                (children.TryGetValue(parent.Id, out List<NoteRowVm>? siblings) ? siblings : children[parent.Id] = []).Add(note);
            }
            else
            {
                top.Add(note);
            }
        }

        var result = new List<object>(all.Count);
        Add(top, 0);
        return result;

        void Add(List<NoteRowVm> level, int depth)
        {
            level.Sort(SelectedSort.Comparison);
            foreach (NoteRowVm note in level)
            {
                note.SetDepth(depth);
                result.Add(note);
                if (children.TryGetValue(note.Id, out List<NoteRowVm>? kids))
                {
                    Add(kids, depth + 1);
                }
            }
        }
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
        foreach (TaskRowVm milestone in milestones)
        {
            List<TaskRowVm> kids = children[milestone.Id];
            milestone.SetProgress(kids.Count(k => k.Model.Done), kids.Count);
            milestone.SetIndent(false);

            var visibleKids = kids.Where(Visible).ToList();
            if (!Visible(milestone) && visibleKids.Count == 0)
            {
                continue;
            }

            visibleKids.Sort(SelectedSort.Comparison);
            result.Add(milestone);
            foreach (TaskRowVm kid in visibleKids)
            {
                kid.SetIndent(true);
                result.Add(kid);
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
                task.SetIndent(grouped);
                result.Add(task);
            }
        }

        return result;
    }

    /// <summary>Turns <see cref="Rows"/> into <paramref name="desired"/> with removes, moves and inserts only.</summary>
    private void Reconcile(List<object> desired)
    {
        var wanted = new HashSet<object>(desired, ReferenceEqualityComparer.Instance);
        for (int i = Rows.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(Rows[i]))
            {
                Rows.RemoveAt(i);
            }
        }

        for (int i = 0; i < desired.Count; i++)
        {
            object want = desired[i];
            if (i < Rows.Count && ReferenceEquals(Rows[i], want))
            {
                continue;
            }

            int current = -1;
            for (int j = i + 1; j < Rows.Count; j++)
            {
                if (ReferenceEquals(Rows[j], want))
                {
                    current = j;
                    break;
                }
            }

            if (current < 0)
            {
                Rows.Insert(i, want);
            }
            else
            {
                Rows.Move(current, i);
            }
        }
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
        if (!StateCache.TryGetValue(List.Path, out ViewState? state))
        {
            return;
        }

        _restoring = true;
        try
        {
            SelectedSort = SortOptions.FirstOrDefault(o => o.Key == state.SortKey) ?? SortOptions[0];
            FilterText = state.Filter;
            StatusFilterIndex = state.StatusFilter;
            HideCompleted = state.HideCompleted;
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
                Name = List.Name;
                Subtitle = List.Project.Name;
                return;

            case ChangeKind.ItemAdded when mine:
                EnsureRow(e.Item!);
                break;

            case ChangeKind.ItemChanged when mine:
                if (e.PreviousItem is not null && !ReferenceEquals(e.PreviousItem, e.Item) && FindRow(e.PreviousItem) is { } replaced)
                {
                    _rows.Remove(e.PreviousItem);
                    _rows[e.Item!] = replaced;
                    replaced.Attach(e.Item!);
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

    /// <summary>"New task" / "New issue" / "New note"; a task or note starts next to the selection (see <see cref="CurrentParentId"/>).</summary>
    [RelayCommand]
    private Task NewItem()
    {
        Item template = Item.CreateFor(Type);
        if (template.CanBeNested)
        {
            template.ParentId = CurrentParentId;
        }

        return CreateAsync(template, Noun);
    }

    /// <summary>
    /// Where a new task / note goes by default: into the selected milestone, or next to the
    /// selected item (its milestone / parent note); null (top level) when nothing is selected.
    /// </summary>
    private int? CurrentParentId => _selected.FirstOrDefault() switch
    {
        TaskRowVm { Model.IsMilestone: true } milestone => milestone.Id,
        { } row => ParentOf(row.Model),
        null => null,
    };

    /// <summary>"New note inside": a note nested under <paramref name="row"/>.</summary>
    [RelayCommand]
    private Task NewChildNote(NoteRowVm? row)
    {
        row ??= _selected.OfType<NoteRowVm>().FirstOrDefault();
        if (row is null)
        {
            return Task.CompletedTask;
        }

        return CreateAsync(new Note { ParentId = row.Id }, Noun);
    }

    /// <summary>Moves the selection (or <paramref name="request"/>'s row) to the top level of the list.</summary>
    [RelayCommand]
    private Task MoveToTopLevel(NoteRowVm? row) =>
        BulkAsync("Move to top level", Targets(row).Where(r => r.Model.CanBeNested && ParentOf(r.Model) is not null), r => r.Model.ParentId = null);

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
        else if (targets.Any(t => t is NoteRowVm && ItemTree.ChildrenOf(List, t.Model).Any()))
        {
            message += " Notes inside a deleted note move to the top level.";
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

    [RelayCommand]
    private Task MarkDone() => BulkAsync("Mark done", _selected.OfType<TaskRowVm>().Where(r => !r.Model.Done), row => row.Model.Done = true);

    [RelayCommand]
    private Task MarkNotDone() => BulkAsync("Mark not done", _selected.OfType<TaskRowVm>().Where(r => r.Model.Done), row => row.Model.Done = false);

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
        var nestable = items.Where(i => i.CanBeNested).ToList(); // tasks (not milestones) or notes
        string what = MainViewModel.Describe(items);

        if (drop.Into is not null)
        {
            if (Type == ListType.Issues)
            {
                return null;
            }

            switch (drop.Into)
            {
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
                        container is TaskRowVm ? $"Move {what} to milestone '{TitleOf(container.Id)}'" : $"Move {what} into '{TitleOf(container.Id)}'",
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

        bool grouped = Type != ListType.Issues;
        int? parent = grouped ? GroupOf(above, below) : null;
        if (!foreign && parent is { } target && items.Any(i => _rows.Keys.FirstOrDefault(k => k.Id == target) is { } t && ItemTree.IsOrIsUnder(List, t, i)))
        {
            return DropPlan.Refused($"Cannot move {what} into itself");
        }

        bool parentChange = grouped && (foreign ? parent is not null : nestable.Any(t => ParentOf(t) != parent));
        bool reorder = IsManualSort;
        if (!foreign && !reorder && !parentChange)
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
            caption = parent is { } id ? (IsTasks ? $"Move {what} to milestone '{TitleOf(id)}'" : $"Move {what} into '{TitleOf(id)}'")
                : IsTasks ? $"Move {what} to Unscheduled" : $"Move {what} to the top level";
        }
        else
        {
            caption = below is ItemRowVm bl ? $"Move {what} before '{bl.Title}'"
                : above is ItemRowVm ab ? $"Move {what} after '{ab.Title}'"
                : $"Move {what} to the end";
        }

        return new DropPlan(caption, () => DropAsync(items, foreign, parent, anchor, after, reorder, parentChange));
    }

    /// <summary>
    /// The milestone / parent note (null = top level) an item inserted between <paramref name="above"/>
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

    /// <summary>The id of the item's milestone / parent note as the list shows it; a broken parent link counts as top level.</summary>
    private int? ParentOf(Item item) => ReferenceEquals(item.List, List) ? ItemTree.ParentOf(List, item)?.Id : null;

    /// <summary>A parent id that points to no milestone in this list counts as unscheduled.</summary>
    private int? NormalizeParent(int? parentId) =>
        parentId is { } id && _rows.Values.OfType<TaskRowVm>().Any(r => r.Model.IsMilestone && r.Id == id) ? id : null;

    private string TitleOf(int id) => _rows.Values.FirstOrDefault(r => r.Id == id) switch
    {
        TaskRowVm task => task.MilestoneMenuText,
        NoteRowVm note => note.MenuText,
        _ => $"#{id}",
    };

    /// <summary>
    /// Applies a drop: items from another list are moved here first (with the owner's
    /// confirmations), then the milestone is set on the tasks and the manual order updated. One
    /// undo entry reverts all of it.
    /// </summary>
    private Task DropAsync(IReadOnlyList<Item> items, bool foreign, int? parent, Item? anchor, bool after, bool reorder, bool parentChange) => RunAsync("Move", async () =>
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

        if (reorder)
        {
            await repo.ReorderAsync(List, MainViewModel.Arrange(MainViewModel.Ordered(List), working, anchor, after));
        }

        string description = foreign ? $"move of {what} to {List}"
            : parentChanges.Count > 0 ? (IsTasks ? $"milestone change of {what}" : $"move of {what}")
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

    private sealed record ViewState(string SortKey, string Filter, int StatusFilter, bool HideCompleted);
}
