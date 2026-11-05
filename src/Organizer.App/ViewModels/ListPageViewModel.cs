using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.Core;
using Organizer.Core.Model;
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
    private readonly ActionReporter _actions;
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
        _actions = new ActionReporter(_logger, (severity, title, message) => _owner.ShowMessage(severity, title, message), () => $"list '{List}'");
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
    private Task ShowHistory(ItemRowVm? row) => row is null ? Task.CompletedTask : _owner.ShowHistoryAsync(row.Model);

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
}
