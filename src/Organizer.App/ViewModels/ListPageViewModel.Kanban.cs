using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Media;
using Organizer.Core.Model;
using Organizer.Core.Settings;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>One column of the issue board: a status with the cards of the issues in that status.</summary>
public sealed partial class KanbanColumnVm : ObservableObject
{
    public KanbanColumnVm(StatusOption status, bool isVisible)
    {
        Status = status;
        IsVisible = isVisible;
    }

    public StatusOption Status { get; }

    public IssueStatus Value => Status.Value;

    public string Name => Status.Text;

    /// <summary>The status colour: the header bar of the column.</summary>
    public Brush Brush => Status.Brush!;

    /// <summary>The status colour, faint: the column background.</summary>
    public Brush Tint => Status.Tint;

    /// <summary>The issues in this status, in the page's sort order. The rows double as cards.</summary>
    public ObservableCollection<IssueRowVm> Cards { get; } = [];

    /// <summary>Shown as a column; hidden ones are listed in the Columns menu only.</summary>
    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    [ObservableProperty]
    public partial string CountText { get; set; } = "0";

    /// <summary>Set by the page so the visible columns share the board width (never narrower than <see cref="ListPageViewModel.MinColumnWidth"/>).</summary>
    [ObservableProperty]
    public partial double Width { get; set; } = ListPageViewModel.MinColumnWidth;

    /// <summary>True while a drag hovers over the column with something it accepts.</summary>
    [ObservableProperty]
    public partial bool IsDropTarget { get; set; }

    public override string ToString() => Name;
}

/// <summary>The board view of an issue list: a column per status, cards dragged between columns change status.</summary>
public sealed partial class ListPageViewModel
{
    public const double MinColumnWidth = 240;

    /// <summary>Gap between columns; the page's panel uses the same value.</summary>
    public const double ColumnSpacing = 12;

    private double _boardWidth;

    /// <summary>The board columns, one per <see cref="IssueStatus"/> in enum order; empty for task and note lists.</summary>
    public IReadOnlyList<KanbanColumnVm> Columns { get; private set; } = [];

    /// <summary>The width available to the board (the page reports it); the visible columns share it, scrolling sideways when that would make them too narrow.</summary>
    public double BoardWidth
    {
        get => _boardWidth;
        set
        {
            _boardWidth = value;
            LayoutColumns();
        }
    }

    private void LayoutColumns()
    {
        int visible = Columns.Count(c => c.IsVisible);
        double width = visible == 0 ? MinColumnWidth : Math.Max(MinColumnWidth, Math.Floor((_boardWidth - ColumnSpacing * (visible - 1)) / visible));
        foreach (KanbanColumnVm column in Columns)
        {
            column.Width = width;
        }
    }

    /// <summary>True when an issue list is shown as a board rather than as rows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsKanban), nameof(ShowsList), nameof(ShowsStatusFilter), nameof(ViewIndex))]
    public partial bool IsKanban { get; set; }

    public bool ShowsKanban => IsIssues && IsKanban;

    public bool ShowsList => !ShowsKanban;

    /// <summary>The board is on screen: board mode and at least one issue (an empty list shows the empty state instead).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsRows))]
    public partial bool ShowsBoard { get; set; }

    public bool ShowsRows => !ShowsBoard;

    /// <summary>The status segments belong to the list; the board has a column per status instead.</summary>
    public bool ShowsStatusFilter => IsIssues && !IsKanban;

    /// <summary>Two-way bound to the Board | List segmented control.</summary>
    public int ViewIndex
    {
        get => IsKanban ? 0 : 1;
        set
        {
            if (value is 0 or 1)
            {
                IsKanban = value == 0;
            }
        }
    }

    private void InitializeKanban()
    {
        if (!IsIssues)
        {
            return;
        }

        AppSettings settings = _settings.Current;
        Columns = ListOptions.Statuses.Select(s => new KanbanColumnVm(s, !settings.KanbanHiddenColumns.Contains(s.Value))).ToArray();
        _restoring = true;
        try
        {
            IsKanban = settings.IssueView == IssueView.Kanban;
        }
        finally
        {
            _restoring = false;
        }
    }

    /// <summary>True when the row is part of the selection (the page asks before it turns a right-clicked row into the selection).</summary>
    public bool IsSelected(ItemRowVm row) => _selected.Contains(row);

    partial void OnIsKanbanChanged(bool value)
    {
        if (!IsIssues || _restoring)
        {
            return;
        }

        ApplyView(reset: true);
        Persist("view", s => s.IssueView = value ? IssueView.Kanban : IssueView.List);
    }

    /// <summary>Switches between the board and the list; the choice is kept in the settings for every issue list.</summary>
    [RelayCommand]
    private void SetView(string? view) => IsKanban = string.Equals(view, "Kanban", StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows or hides a column (Columns menu); the hidden ones are kept in the settings.</summary>
    [RelayCommand]
    private void ToggleColumn(KanbanColumnVm? column)
    {
        if (column is null)
        {
            return;
        }

        column.IsVisible = !column.IsVisible;
        LayoutColumns();
        IssueStatus[] hidden = Columns.Where(c => !c.IsVisible).Select(c => c.Value).ToArray();
        Persist("columns", s => s.KanbanHiddenColumns = hidden);
    }

    /// <summary>Fills the columns from the rows that pass the filter; returns how many cards are shown.</summary>
    private int BuildKanban(Core.Search.SearchMatcher filter, bool reset)
    {
        int shown = 0;
        foreach (KanbanColumnVm column in Columns)
        {
            List<IssueRowVm> cards = _rows.Values.OfType<IssueRowVm>().Where(r => r.Model.Status == column.Value && r.Matches(filter)).ToList();
            cards.Sort(SelectedSort.Comparison);
            if (reset)
            {
                column.Cards.Clear();
                foreach (IssueRowVm card in cards)
                {
                    column.Cards.Add(card);
                }
            }
            else
            {
                Reconcile(column.Cards, cards);
            }

            column.CountText = cards.Count.ToString();
            shown += cards.Count;
        }

        return shown;
    }

    /// <summary>What dropping <paramref name="payload"/> on <paramref name="column"/> would do: set that status on the dragged issues (moving them here first when they come from another list).</summary>
    public DropPlan? PlanColumnDrop(DragPayload payload, KanbanColumnVm column)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(column);
        if (!payload.IsItems || payload.SourceList is null || _repository is null || _disposed || !ShowsKanban)
        {
            return null;
        }

        IReadOnlyList<Item> items = payload.Items;
        if (items.Any(i => i is not Issue))
        {
            return DropPlan.Refused("Only issues go on the board");
        }

        string what = MainViewModel.Describe(items);
        bool foreign = !ReferenceEquals(payload.SourceList, List);
        if (foreign)
        {
            return new DropPlan($"Move {what} to {List} as {column.Name}", () => DropOnColumnAsync(items, column.Value, foreign: true));
        }

        if (items.All(i => ((Issue)i).Status == column.Value))
        {
            return DropPlan.Refused($"Already {column.Name}");
        }

        return new DropPlan($"Set {what} to {column.Name}", () => DropOnColumnAsync(items, column.Value, foreign: false));
    }

    private Task DropOnColumnAsync(IReadOnlyList<Item> items, IssueStatus status, bool foreign) => RunAsync("Change status", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        ItemList? source = items.Count > 0 ? items[0].List : null;
        if (source is null)
        {
            return;
        }

        string what = MainViewModel.Describe(items);
        List<Item> sourceBefore = foreign ? MainViewModel.Ordered(source) : [];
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

        var changes = new List<(Issue Issue, IssueStatus Previous)>();
        foreach (Issue issue in working.OfType<Issue>().Where(i => i.Status != status))
        {
            changes.Add((issue, issue.Status));
            issue.Status = status;
            await repo.SaveItemAsync(issue);
            FindRow(issue)?.Refresh();
        }

        ApplyView(reset: false);
        _owner.RecordUndo(foreign ? $"move of {what} to {List}" : $"status change of {what}", async () =>
        {
            if (moved is not null)
            {
                await _owner.MoveBackAsync(moved, source, sourceBefore);
                return;
            }

            foreach ((Issue issue, IssueStatus previous) in changes)
            {
                if (ReferenceEquals(issue.List, List))
                {
                    issue.Status = previous;
                    await repo.SaveItemAsync(issue);
                }
            }
        });
    });

    private void Persist(string what, Action<AppSettings> apply)
    {
        _ = PersistAsync();

        async Task PersistAsync()
        {
            try
            {
                await _settings.UpdateAsync(apply);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not save the board {What}", what);
            }
        }
    }

    /// <summary>Minimal diff of <paramref name="target"/> towards <paramref name="desired"/>, so the ListView keeps its scroll position and selection.</summary>
    private static void Reconcile<T>(ObservableCollection<T> target, List<T> desired) where T : class
    {
        var wanted = new HashSet<T>(desired, ReferenceEqualityComparer.Instance);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (int i = 0; i < desired.Count; i++)
        {
            T want = desired[i];
            if (i < target.Count && ReferenceEquals(target[i], want))
            {
                continue;
            }

            int current = -1;
            for (int j = i + 1; j < target.Count; j++)
            {
                if (ReferenceEquals(target[j], want))
                {
                    current = j;
                    break;
                }
            }

            if (current < 0)
            {
                target.Insert(i, want);
            }
            else
            {
                target.Move(current, i);
            }
        }
    }
}
