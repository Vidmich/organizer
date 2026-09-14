using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.App.Views;
using Organizer.Core.Markdown;
using Organizer.Core.Model;
using Organizer.Core.Settings;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>How the body area of the editor is laid out.</summary>
public enum EditorViewMode
{
    Edit,
    Split,
    Preview,

    /// <summary>The preview, editable in place: the block under the caret shows its raw Markdown.</summary>
    Hybrid,
}

/// <summary>Entry of the milestone drop-down; <see cref="Item"/> is null for "None".</summary>
public sealed class ParentOption
{
    public ParentOption(Item? item)
    {
        Item = item;
        Text = item is null ? "None" : item.Title.Length == 0 ? $"#{item.Id}" : item.Title;
    }

    public Item? Item { get; }

    public string Text { get; }

    public int? Id => Item?.Id;

    public override string ToString() => Text;
}

/// <summary>
/// View model of <see cref="Views.ItemPage"/>: an editable copy of one <see cref="Item"/>'s fields,
/// dirty tracking, save / autosave, the debounced Markdown preview, and the reaction to changes
/// that reach the item from elsewhere (tree rename, MCP, another program editing the file).
/// Disposed when the page is navigated away from.
/// <para>
/// For an <see cref="ItemDraft"/> the editor opens on a not-yet-created item with a default title
/// ("Note #3"); the first save creates it in the list, and leaving without changes creates nothing.
/// </para>
/// </summary>
public sealed partial class ItemPageViewModel : ObservableObject, IDisposable
{
    private const int PreviewDelayMs = 250;
    private const int AutosaveDelayMs = 2000;

    /// <summary>Edit / Split / Preview / Hybrid is remembered for the session; the session starts in Hybrid.</summary>
    private static EditorViewMode _lastViewMode = EditorViewMode.Hybrid;

    private readonly MainViewModel _owner;
    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<ItemPageViewModel> _logger;
    private readonly IOrganizerRepository? _repository;
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _autosaveCts;
    private Item? _replacement;
    private ItemList? _draftList;
    private string _projectName = "";
    private string _listName = "";
    private string _listPath = "";
    private bool _loading;
    private bool _saving;
    private Task<bool>? _saveInFlight;
    private bool _previewStale;
    private bool _bodyFromEditor;
    private bool _syncingSettings;
    private bool _disposed;

    public ItemPageViewModel(
        Item item,
        MainViewModel owner,
        IWorkspaceService workspace,
        ISettingsService settings,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        ILogger<ItemPageViewModel> logger)
        : this(item, draftList: null, owner, workspace, settings, dialogs, dispatcher, logger)
    {
    }

    public ItemPageViewModel(
        ItemDraft draft,
        MainViewModel owner,
        IWorkspaceService workspace,
        ISettingsService settings,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        ILogger<ItemPageViewModel> logger)
        : this((draft ?? throw new ArgumentNullException(nameof(draft))).Template, draft.List, owner, workspace, settings, dialogs, dispatcher, logger)
    {
    }

    private ItemPageViewModel(
        Item item,
        ItemList? draftList,
        MainViewModel owner,
        IWorkspaceService workspace,
        ISettingsService settings,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        ILogger<ItemPageViewModel> logger)
    {
        Model = item ?? throw new ArgumentNullException(nameof(item));
        _draftList = draftList;
        IsDraft = draftList is not null;
        _owner = owner;
        _settings = settings;
        _dialogs = dialogs;
        _dispatcher = dispatcher;
        _logger = logger;
        _repository = workspace.Repository;

        Labels.CollectionChanged += OnChipsChanged;
        Tags.CollectionChanged += OnChipsChanged;

        ViewMode = _lastViewMode;
        Autosave = settings.Current.Autosave;
        SpellCheck = settings.Current.SpellCheck;
        LoadFromModel();

        if (_repository is not null)
        {
            _repository.Changed += OnRepositoryChanged;
        }

        _settings.Changed += OnSettingsChanged;
    }

    // ----- identity -----------------------------------------------------------------------------

    /// <summary>The item being edited. Replaced by <see cref="Rebind"/> after an external reload.</summary>
    public Item Model { get; private set; }

    /// <summary>The list the item belongs to, or will be created in while it is a draft.</summary>
    private ItemList? CurrentList => _draftList ?? Model.List;

    /// <summary>"Note #3" / "Milestone #7": the title a new item starts with.</summary>
    public static string DefaultTitle(Item template, int id) => template switch
    {
        Issue => $"Issue #{id}",
        TaskItem { IsMilestone: true } => $"Milestone #{id}",
        TaskItem => $"Task #{id}",
        _ => $"Note #{id}",
    };

    public bool IsIssue => Model is Issue;

    public bool IsTask => Model is TaskItem;

    public bool IsNote => Model is Note;

    public string TypeName => Model switch
    {
        Issue => "Issue",
        TaskItem => "Task",
        _ => "Note",
    };

    public string Noun => TypeName.ToLowerInvariant();

    public IReadOnlyList<StatusOption> Statuses => ListOptions.Statuses;

    public IReadOnlyList<PriorityOption> Priorities => ListOptions.Priorities;

    /// <summary>Folder the preview resolves relative links and images against (the list folder, remembered across a delete).</summary>
    public string BaseFolder => _listPath;

    /// <summary><c>organizer://Project/List/12</c>; empty while the item is a draft.</summary>
    public string Link => Model.List is null || IsDraft
        ? ""
        : $"organizer://{Uri.EscapeDataString(Model.List.Project.Name)}/{Uri.EscapeDataString(Model.List.Name)}/{Model.Id}";

    // ----- header -------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string Glyph { get; set; } = "";

    /// <summary>"Project / List · #12".</summary>
    [ObservableProperty]
    public partial string Breadcrumb { get; set; } = "";

    // ----- editable fields ----------------------------------------------------------------------

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    /// <summary>Editor text as the TextBox delivers it (<c>\r</c> line breaks); normalised on compare and save.</summary>
    [ObservableProperty]
    public partial string Body { get; set; } = "";

    [ObservableProperty]
    public partial StatusOption Status { get; set; } = ListOptions.Statuses[0];

    [ObservableProperty]
    public partial PriorityOption Priority { get; set; } = ListOptions.ForPriority(Core.Model.Priority.Medium);

    public ObservableCollection<string> Labels { get; } = [];

    public ObservableCollection<string> Tags { get; } = [];

    [ObservableProperty]
    public partial bool Done { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDue))]
    public partial DateTimeOffset? Due { get; set; }

    public bool HasDue => Due is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsParentPicker))]
    [NotifyPropertyChangedFor(nameof(IsDoneDerived))]
    [NotifyPropertyChangedFor(nameof(IsDoneEditable))]
    [NotifyPropertyChangedFor(nameof(DoneToolTip))]
    public partial bool IsMilestone { get; set; }

    /// <summary>A milestone with tasks is done exactly when they all are; its Done cannot be set by hand (see <see cref="MilestoneState"/>).</summary>
    public bool IsDoneDerived => IsMilestone && Model is TaskItem task && CurrentList is { } list && MilestoneState.IsDerived(list, task);

    public bool IsDoneEditable => IsEditable && !IsDoneDerived;

    public string DoneToolTip => IsDoneDerived ? "Done when all of the milestone's tasks are done" : "";

    /// <summary>Tasks pick a milestone (milestones themselves cannot be nested). Notes show where they are in the breadcrumb instead.</summary>
    public bool ShowsParentPicker => IsTask && !IsMilestone;

    /// <summary>Caption of the parent picker.</summary>
    public string ParentPickerLabel => "Milestone";

    /// <summary>"None" plus the milestones of the list.</summary>
    public ObservableCollection<ParentOption> ParentOptions { get; } = [];

    [ObservableProperty]
    public partial ParentOption? Parent { get; set; }

    // ----- a milestone's tasks ------------------------------------------------------------------

    /// <summary>The tasks assigned to this milestone, in the list's manual order (see <see cref="MilestoneTaskVm"/>).</summary>
    private readonly List<MilestoneTaskVm> _milestoneTasks = [];

    /// <summary>What the tasks pane lists: each of <see cref="_milestoneTasks"/> followed by its <see cref="MilestoneSubTaskVm"/> rows while expanded.</summary>
    public ObservableCollection<object> MilestoneRows { get; } = [];

    /// <summary>The tasks pane is shown for a saved milestone (nothing can be assigned to a draft yet).</summary>
    public bool ShowsMilestoneTasks => Model is TaskItem { IsMilestone: true } && !IsDraft;

    /// <summary>"2 of 5 done" / "No tasks yet".</summary>
    [ObservableProperty]
    public partial string MilestoneTasksSummary { get; set; } = "";

    // ----- read-only info -----------------------------------------------------------------------

    [ObservableProperty]
    public partial string CreatedText { get; set; } = "";

    [ObservableProperty]
    public partial string UpdatedText { get; set; } = "";

    [ObservableProperty]
    public partial string FilePath { get; set; } = "";

    [ObservableProperty]
    public partial string FileName { get; set; } = "";

    // ----- state --------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsDirty { get; set; }

    /// <summary>The item no longer exists on disk; nothing can be saved any more.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    [NotifyPropertyChangedFor(nameof(IsDoneEditable))]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    public partial bool IsDeleted { get; set; }

    /// <summary>The item has not been created yet (see <see cref="ItemDraft"/>); the first save creates it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    [NotifyPropertyChangedFor(nameof(Link))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    public partial bool IsDraft { get; private set; }

    public bool IsEditable => !IsDeleted;

    /// <summary>A draft has no file to delete; leaving it untouched discards it.</summary>
    public bool CanDelete => IsEditable && !IsDraft;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; set; }

    /// <summary>The item changed on disk or elsewhere in the app while the editor had unsaved changes.</summary>
    [ObservableProperty]
    public partial bool HasExternalChange { get; set; }

    [ObservableProperty]
    public partial string ExternalChangeText { get; set; } = "";

    [ObservableProperty]
    public partial string DeletedText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ViewModeIndex))]
    [NotifyPropertyChangedFor(nameof(IsEditorVisible))]
    [NotifyPropertyChangedFor(nameof(IsPreviewVisible))]
    [NotifyPropertyChangedFor(nameof(IsSplit))]
    [NotifyPropertyChangedFor(nameof(IsHybrid))]
    public partial EditorViewMode ViewMode { get; set; }

    /// <summary>Two-way bound to the Edit | Split | Preview | Hybrid segmented control.</summary>
    public int ViewModeIndex
    {
        get => (int)ViewMode;
        set
        {
            if (value is >= 0 and <= 3)
            {
                ViewMode = (EditorViewMode)value;
            }
        }
    }

    public bool IsEditorVisible => ViewMode is EditorViewMode.Edit or EditorViewMode.Split;

    /// <summary>The preview control is on screen; in hybrid mode it is the editor.</summary>
    public bool IsPreviewVisible => ViewMode != EditorViewMode.Edit;

    public bool IsSplit => ViewMode == EditorViewMode.Split;

    public bool IsHybrid => ViewMode == EditorViewMode.Hybrid;

    /// <summary>The rendered body with the source it came from; <see cref="PreviewDocument.FromEditor"/> tells the hybrid editor its own keystrokes from changes made elsewhere.</summary>
    [ObservableProperty]
    public partial PreviewDocument Preview { get; set; } = PreviewDocument.Empty;

    /// <summary>Mirrors <see cref="AppSettings.Autosave"/>; toggling it here saves the setting.</summary>
    [ObservableProperty]
    public partial bool Autosave { get; set; }

    /// <summary>Mirrors <see cref="AppSettings.SpellCheck"/>: the title and body boxes run the Windows spell checker.</summary>
    [ObservableProperty]
    public partial bool SpellCheck { get; set; }

    public bool CanSave => IsDirty && !IsDeleted && !IsSaving;

    /// <summary>Raised when the page should put the caret into the body editor.</summary>
    public event EventHandler? EditorFocusRequested;

    // ----- loading ------------------------------------------------------------------------------

    /// <summary>Copies every field from <see cref="Model"/> into the editor and clears the dirty state.</summary>
    private void LoadFromModel()
    {
        _loading = true;
        try
        {
            Title = Model.Title;
            Body = Model.Body;
            ReplaceAll(Tags, Model.Tags);
            switch (Model)
            {
                case Issue issue:
                    Status = ListOptions.ForStatus(issue.Status);
                    Priority = ListOptions.ForPriority(issue.Priority);
                    ReplaceAll(Labels, issue.Labels);
                    break;
                case TaskItem task:
                    Done = task.Done;
                    Due = ToDateTimeOffset(task.Due);
                    Priority = ListOptions.ForPriority(task.Priority);
                    IsMilestone = task.IsMilestone;
                    RebuildParentOptions(task.ParentId);
                    break;
            }

            RefreshInfo();
        }
        finally
        {
            _loading = false;
        }

        CancelAutosave();
        IsDirty = false;
        UpdateTitleBar();
        RenderPreviewNow();
        RefreshDoneState();
        RefreshMilestoneTasks();
    }

    /// <summary>Re-evaluates whether Done follows the milestone's tasks (their set may have changed).</summary>
    private void RefreshDoneState()
    {
        OnPropertyChanged(nameof(IsDoneDerived));
        OnPropertyChanged(nameof(IsDoneEditable));
        OnPropertyChanged(nameof(DoneToolTip));
    }

    /// <summary>Shows the Done the repository derived for a milestone (see <see cref="RepositoryChangedEventArgs.IsDerived"/>) without touching the rest of the editor.</summary>
    private void FollowDerivedDone()
    {
        if (Model is TaskItem task && Done != task.Done)
        {
            _loading = true;
            try
            {
                Done = task.Done;
            }
            finally
            {
                _loading = false;
            }
        }

        RefreshInfo();
        RefreshDoneState();
        IsDirty = ComputeDirty();
    }

    /// <summary>Re-reads the parts that the store owns (timestamps, path, glyph, breadcrumb).</summary>
    private void RefreshInfo()
    {
        if (CurrentList is { } list)
        {
            // Remembered so the item can be found again after it was detached (deleted, reloaded).
            _projectName = list.Project.Name;
            _listName = list.Name;
            _listPath = list.Path;
        }

        Glyph = TreeGlyphs.ForItem(Model);
        string location = Model.Folder is { } folder ? $"{_projectName} / {_listName} / {folder.RelativePath.Replace("/", " / ")}" : $"{_projectName} / {_listName}";
        if (IsDraft)
        {
            Breadcrumb = $"{location} · new {Noun}";
            CreatedText = "Not saved yet";
            UpdatedText = "Saving creates the file";
        }
        else
        {
            Breadcrumb = Model.List is null ? $"#{Model.Id}" : $"{location} · #{Model.Id}";
            CreatedText = $"Created {ListOptions.Relative(Model.Created)} ({ListOptions.Exact(Model.Created)})";
            UpdatedText = $"Updated {ListOptions.Relative(Model.Updated)} ({ListOptions.Exact(Model.Updated)})";
        }

        FilePath = Model.FilePath;
        FileName = Model.FilePath.Length == 0 ? "" : Path.GetFileName(Model.FilePath);
        OnPropertyChanged(nameof(Link));
        OnPropertyChanged(nameof(BaseFolder));
    }

    private void RebuildParentOptions(int? selectedId)
    {
        ParentOptions.Clear();
        ParentOptions.Add(new ParentOption(null));
        if (CurrentList is { } list)
        {
            foreach (TaskItem milestone in list.Items.OfType<TaskItem>()
                .Where(t => t.IsMilestone && t.Id != Model.Id)
                .OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(t => t.Id))
            {
                ParentOptions.Add(new ParentOption(milestone));
            }
        }

        Parent = ParentOptions.FirstOrDefault(o => o.Id == selectedId) ?? ParentOptions[0];
    }

    /// <summary>
    /// Rebuilds the tasks pane from the list: rows of tasks that stay are kept (and re-read), the
    /// rest are added or removed, and the order follows the list's manual order.
    /// </summary>
    private void RefreshMilestoneTasks()
    {
        OnPropertyChanged(nameof(ShowsMilestoneTasks));
        if (!ShowsMilestoneTasks || CurrentList is not { } list)
        {
            _milestoneTasks.Clear();
            MilestoneRows.Clear();
            MilestoneTasksSummary = "";
            return;
        }

        List<TaskItem> tasks = list.Items.OfType<TaskItem>()
            .Where(t => !t.IsMilestone && t.ParentId == Model.Id)
            .OrderBy(t => t.Order)
            .ThenBy(t => t.Id)
            .ToList();
        _milestoneTasks.RemoveAll(row => !tasks.Any(t => t.Id == row.Id));
        for (int i = 0; i < tasks.Count; i++)
        {
            TaskItem task = tasks[i];
            int at = _milestoneTasks.FindIndex(row => row.Id == task.Id);
            if (at < 0)
            {
                _milestoneTasks.Insert(i, new MilestoneTaskVm(this, task));
            }
            else
            {
                MilestoneTaskVm row = _milestoneTasks[at];
                if (at != i)
                {
                    _milestoneTasks.RemoveAt(at);
                    _milestoneTasks.Insert(i, row);
                }

                row.Attach(task);
            }
        }

        SyncMilestoneRows();
        int done = tasks.Count(t => t.Done);
        MilestoneTasksSummary = tasks.Count == 0 ? "No tasks yet" : $"{done} of {tasks.Count} done";
    }

    /// <summary>Brings <see cref="MilestoneRows"/> in line with the tasks and their expanded state, moving rather than re-creating rows.</summary>
    private void SyncMilestoneRows()
    {
        var wanted = new List<object>();
        foreach (MilestoneTaskVm task in _milestoneTasks)
        {
            wanted.Add(task);
            if (task.IsExpanded)
            {
                wanted.AddRange(task.SubTasks);
            }
        }

        for (int i = MilestoneRows.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(MilestoneRows[i]))
            {
                MilestoneRows.RemoveAt(i);
            }
        }

        for (int i = 0; i < wanted.Count; i++)
        {
            int at = MilestoneRows.IndexOf(wanted[i]);
            if (at < 0)
            {
                MilestoneRows.Insert(i, wanted[i]);
            }
            else if (at != i)
            {
                MilestoneRows.Move(at, i);
            }
        }
    }

    /// <summary>A task row of the pane was expanded or collapsed: its sub-task rows appear or go.</summary>
    internal void MilestoneRowExpandedChanged() => SyncMilestoneRows();

    /// <summary>The Done checkbox of a task row in the pane: saves the task; this milestone's own Done then follows (see <see cref="MilestoneState"/>).</summary>
    internal void SetMilestoneTaskDone(MilestoneTaskVm row, bool done) => _ = RunAsync(done ? "Mark done" : "Mark not done", async () =>
    {
        if (_repository is null)
        {
            row.Refresh();
            return;
        }

        row.Model.Done = done;
        try
        {
            await _repository.SaveItemAsync(row.Model);
        }
        finally
        {
            row.Refresh(); // back to what was saved (or not)
        }
    });

    /// <summary>A sub-task checkbox of a task row in the pane: saves the task with the rewritten body.</summary>
    internal void SetMilestoneTaskBody(MilestoneTaskVm row, string body, string action) => _ = RunAsync(action, async () =>
    {
        if (_repository is null)
        {
            row.Refresh();
            return;
        }

        row.Model.Body = body;
        try
        {
            await _repository.SaveItemAsync(row.Model);
        }
        finally
        {
            row.Refresh(); // back to what was saved (or not)
            SyncMilestoneRows();
        }
    });

    /// <summary>The "New task" button of the tasks pane: opens a draft task already assigned to this milestone.</summary>
    [RelayCommand]
    private Task NewMilestoneTask() => RunAsync("Create task", () => CurrentList is { } list && ShowsMilestoneTasks
        ? _owner.StartDraftAsync(list, new TaskItem { ParentId = Model.Id })
        : Task.CompletedTask);

    /// <summary>Opens the page of a task in the tasks pane (a sub-task row opens the task it belongs to).</summary>
    [RelayCommand]
    private void OpenMilestoneTask(object? row)
    {
        TaskItem? task = row switch
        {
            MilestoneTaskVm t => t.Model,
            MilestoneSubTaskVm s => s.Task.Model,
            _ => null,
        };
        if (task is not null)
        {
            _owner.OpenItem(task);
        }
    }

    private static void ReplaceAll(ObservableCollection<string> target, IEnumerable<string> source)
    {
        target.Clear();
        foreach (string s in source)
        {
            target.Add(s);
        }
    }

    // ----- change tracking ----------------------------------------------------------------------

    partial void OnTitleChanged(string value)
    {
        MarkChanged();
        UpdateTitleBar();
    }

    partial void OnBodyChanged(string value)
    {
        MarkChanged();
        if (!_loading)
        {
            SchedulePreview();
        }
    }

    /// <summary>
    /// A change typed in the hybrid editor: the body follows it like the text box would. Leaving the
    /// edited block (<see cref="HybridEdit.Commit"/>) renders at once so the block is back in shape
    /// before the next click; keystrokes in between take the usual debounced path.
    /// </summary>
    public void ApplyHybridEdit(HybridEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (_disposed || !IsEditable)
        {
            return;
        }

        _bodyFromEditor = true;
        try
        {
            Body = edit.Text;
            if (edit.Commit)
            {
                RenderPreviewNow();
            }
        }
        finally
        {
            _bodyFromEditor = false;
        }
    }

    partial void OnStatusChanged(StatusOption value) => MarkChanged();

    partial void OnPriorityChanged(PriorityOption value) => MarkChanged();

    partial void OnDoneChanged(bool value) => MarkChanged();

    partial void OnDueChanged(DateTimeOffset? value) => MarkChanged();

    partial void OnIsMilestoneChanged(bool value) => MarkChanged();

    partial void OnParentChanged(ParentOption? value) => MarkChanged();

    private void OnChipsChanged(object? sender, NotifyCollectionChangedEventArgs e) => MarkChanged();

    partial void OnViewModeChanged(EditorViewMode value)
    {
        _lastViewMode = value;
        if (IsPreviewVisible && _previewStale)
        {
            RenderPreviewNow();
        }
    }

    partial void OnIsDirtyChanged(bool value) => UpdateTitleBar();

    partial void OnAutosaveChanged(bool value)
    {
        if (_syncingSettings || _settings.Current.Autosave == value)
        {
            return;
        }

        _ = RunAsync("Change autosave setting", () => _settings.UpdateAsync(s => s.Autosave = value));
        if (value && IsDirty)
        {
            ScheduleAutosave();
        }
        else if (!value)
        {
            CancelAutosave();
        }
    }

    private void MarkChanged()
    {
        if (_loading)
        {
            return;
        }

        IsDirty = ComputeDirty();
        if (IsDirty && Autosave && !IsDeleted)
        {
            ScheduleAutosave();
        }
        else if (!IsDirty)
        {
            CancelAutosave();
        }
    }

    private bool ComputeDirty()
    {
        if (Title.Trim() != Model.Title || NormalizedBody != Model.Body || !Tags.SequenceEqual(Model.Tags, StringComparer.Ordinal))
        {
            return true;
        }

        return Model switch
        {
            Issue issue => Status.Value != issue.Status || Priority.Value != issue.Priority || !Labels.SequenceEqual(issue.Labels, StringComparer.Ordinal),
            TaskItem task => Done != task.Done || ToDateOnly(Due) != task.Due || Priority.Value != task.Priority
                || IsMilestone != task.IsMilestone || (IsMilestone ? task.ParentId is not null : Parent?.Id != task.ParentId),
            _ => false,
        };
    }

    private string NormalizedBody => Body.ReplaceLineEndings("\n");

    private void ApplyToModel()
    {
        string title = Title.Trim();
        Model.Title = title.Length == 0 ? "Untitled" : title;
        Model.Body = NormalizedBody;
        Model.Tags = Tags.ToList();
        switch (Model)
        {
            case Issue issue:
                issue.Status = Status.Value;
                issue.Priority = Priority.Value;
                issue.Labels = Labels.ToList();
                break;
            case TaskItem task:
                task.Done = Done;
                task.Due = ToDateOnly(Due);
                task.Priority = Priority.Value;
                task.IsMilestone = IsMilestone;
                task.ParentId = IsMilestone ? null : Parent?.Id;
                break;
        }
    }

    private void UpdateTitleBar() => _owner.SetEditorState(Title.Trim(), IsDirty);

    private static DateTimeOffset? ToDateTimeOffset(DateOnly? date) =>
        date is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)) : null;

    private static DateOnly? ToDateOnly(DateTimeOffset? value) =>
        value is { } v ? DateOnly.FromDateTime(v.LocalDateTime) : null;

    // ----- preview ------------------------------------------------------------------------------

    private void SchedulePreview()
    {
        _previewCts?.Cancel();
        if (!IsPreviewVisible)
        {
            _previewStale = true;
            return;
        }

        var cts = new CancellationTokenSource();
        _previewCts = cts;
        _ = RenderPreviewLaterAsync(_bodyFromEditor, cts.Token);
    }

    private async Task RenderPreviewLaterAsync(bool fromEditor, CancellationToken ct)
    {
        try
        {
            await Task.Delay(PreviewDelayMs, ct);
            string body = NormalizedBody;
            string html = await Task.Run(() => MarkdownHtml.Render(body), ct);
            if (!ct.IsCancellationRequested)
            {
                Preview = new PreviewDocument(html, body, fromEditor);
                _previewStale = false;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Rendering the preview failed");
        }
    }

    private void RenderPreviewNow()
    {
        _previewCts?.Cancel();
        if (!IsPreviewVisible)
        {
            _previewStale = true;
            return;
        }

        try
        {
            string body = NormalizedBody;
            Preview = new PreviewDocument(MarkdownHtml.Render(body), body, _bodyFromEditor);
            _previewStale = false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Rendering the preview failed");
        }
    }

    // ----- save ---------------------------------------------------------------------------------

    private void ScheduleAutosave()
    {
        _autosaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _autosaveCts = cts;
        _ = AutosaveLaterAsync(cts.Token);
    }

    private void CancelAutosave()
    {
        _autosaveCts?.Cancel();
        _autosaveCts = null;
    }

    private async Task AutosaveLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(AutosaveDelayMs, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ct.IsCancellationRequested && CanSave && !HasExternalChange)
        {
            await SaveAsync();
        }
    }

    /// <summary>
    /// The Save button / Ctrl+S: writes the item and, when that worked, closes the editor by showing
    /// the item's list. Autosave and the "Save changes?" prompt use <see cref="SaveAsync"/> directly
    /// and leave the page where it is.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        if (await SaveAsync() && Model.List is not null)
        {
            _owner.ShowLocation(Model); // the folder's page for a note in a folder, else the list's
        }
    }

    /// <summary>
    /// Writes the editor's fields to the file (a draft is created in its list first, see
    /// <see cref="MainViewModel.CommitDraftAsync"/>). Returns true when the item is clean afterwards.
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (!CanSave || _repository is null)
        {
            return !IsDirty;
        }

        CancelAutosave();
        var completion = new TaskCompletionSource<bool>();
        _saveInFlight = completion.Task;
        IsSaving = true;
        _saving = true;
        bool clean = false;
        try
        {
            ApplyToModel();
            if (_draftList is { } draftList)
            {
                string defaultTitle = DefaultTitle(Model, draftList.NextId);
                await _owner.CommitDraftAsync(draftList, Model);
                _draftList = null;
                IsDraft = false;
                if (Model.Title == defaultTitle && Model.Title != DefaultTitle(Model, Model.Id))
                {
                    // Someone else took the id the default title was made for; keep it truthful.
                    Model.Title = DefaultTitle(Model, Model.Id);
                    await _repository.SaveItemAsync(Model);
                }
            }
            else
            {
                await _repository.SaveItemAsync(Model);
            }

            HasExternalChange = false;
            _replacement = null;
            RefreshInfo();
            if (Title.Trim() != Model.Title)
            {
                // Blank titles are saved as "Untitled"; show what was written.
                _loading = true;
                Title = Model.Title;
                _loading = false;
            }

            FollowDerivedDone(); // a milestone with tasks keeps the Done its tasks dictate
            RefreshMilestoneTasks(); // the item may have become a milestone, or stopped being one
            clean = true;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving {Item} failed", Model);
            _owner.ShowMessage(InfoBarSeverity.Error, "Save failed", ex.Message);
            return false;
        }
        finally
        {
            _saving = false;
            IsSaving = false;
            _saveInFlight = null;
            completion.SetResult(clean);
        }
    }

    /// <summary>Navigation guard: offers to save unsaved changes. False means "stay here".</summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (_saveInFlight is { } saving)
        {
            // A save (Ctrl+S, autosave, a draft being created) is writing right now: judge the
            // state it leaves behind instead of asking about changes on their way to disk.
            await saving;
        }

        if (!IsDirty || IsDeleted)
        {
            return true;
        }

        string name = Title.Trim().Length == 0 ? $"#{Model.Id}" : Title.Trim();
        (string question, string detail) = IsDraft
            ? ($"Create '{name}'?", $"The new {Noun} has not been saved yet.")
            : ($"Save changes to '{name}'?", $"The {Noun} has unsaved changes.");
        switch (await _dialogs.AskSaveAsync(question, detail))
        {
            case SaveChoice.Save:
                return await SaveAsync();
            case SaveChoice.Discard:
                IsDirty = false;
                return true;
            default:
                return false;
        }
    }

    // ----- commands -----------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task Delete() => _owner.DeleteItemAsync(Model);

    [RelayCommand]
    private void OpenFile() => Run("Open file", () =>
    {
        if (Model.FilePath.Length > 0)
        {
            ShellLauncher.OpenFile(Model.FilePath);
        }
    });

    [RelayCommand]
    private void ShowInExplorer() => Run("Show in Explorer", () =>
    {
        if (Model.FilePath.Length > 0)
        {
            ShellLauncher.RevealInExplorer(Model.FilePath);
        }
    });

    [RelayCommand]
    private void CopyLink() => Run("Copy link", () =>
    {
        if (Link.Length > 0)
        {
            ShellLauncher.CopyText(Link);
            _owner.ShowMessage(InfoBarSeverity.Success, "Link copied", Link);
        }
    });

    [RelayCommand]
    private void ClearDue() => Due = null;

    /// <summary>"Reload": drops the editor's changes in favour of the version on disk / elsewhere.</summary>
    [RelayCommand]
    private void ReloadFromDisk()
    {
        HasExternalChange = false;
        if (_replacement is not null)
        {
            Rebind(_replacement);
        }
        else
        {
            LoadFromModel();
        }
    }

    /// <summary>"Keep my version": the next save overwrites whatever changed outside.</summary>
    [RelayCommand]
    private void KeepMyVersion()
    {
        HasExternalChange = false;
        _replacement = null;
        if (Autosave && IsDirty)
        {
            ScheduleAutosave();
        }
    }

    /// <summary>Opens an <c>organizer://</c> link from the preview in the tree.</summary>
    public bool OpenOrganizerLink(string link) => _owner.OpenLink(link);

    /// <summary>Labels used by issues of the same project, minus the ones already set, matching <paramref name="text"/>.</summary>
    public IReadOnlyList<string> SuggestLabels(string text) =>
        Suggest(ProjectItems().OfType<Issue>().SelectMany(i => i.Labels), Labels, text);

    /// <summary>Tags used anywhere in the same project, minus the ones already set, matching <paramref name="text"/>.</summary>
    public IReadOnlyList<string> SuggestTags(string text) =>
        Suggest(ProjectItems().SelectMany(i => i.Tags), Tags, text);

    private IEnumerable<Item> ProjectItems() =>
        CurrentList?.Project.Lists.SelectMany(l => l.Items) ?? [];

    private static IReadOnlyList<string> Suggest(IEnumerable<string> pool, IEnumerable<string> chosen, string text)
    {
        string needle = text.Trim();
        return pool
            .Where(s => needle.Length == 0 || s.Contains(needle, StringComparison.CurrentCultureIgnoreCase))
            .Except(chosen, StringComparer.OrdinalIgnoreCase)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s.StartsWith(needle, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
            .ThenBy(s => s, StringComparer.CurrentCultureIgnoreCase)
            .Take(12)
            .ToList();
    }

    /// <summary>Asks the page to focus the body editor.</summary>
    public void FocusEditor() => EditorFocusRequested?.Invoke(this, EventArgs.Empty);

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
            _logger.LogError(ex, "Applying repository change {Change} to the editor failed", e);
        }
    });

    private void ApplyChange(RepositoryChangedEventArgs e)
    {
        switch (e.Kind)
        {
            case ChangeKind.Reset:
                ResolveAfterReload();
                return;

            case ChangeKind.StructureChanged:
                if (ConcernsMyList(e.Project, e.List))
                {
                    ResolveAfterReload();
                }

                return;

            case ChangeKind.ProjectRenamed when ReferenceEquals(e.Project, CurrentList?.Project):
            case ChangeKind.ListRenamed when ReferenceEquals(e.List, CurrentList):
            case ChangeKind.ListMoved when ReferenceEquals(e.List, CurrentList):
            case ChangeKind.FolderRenamed or ChangeKind.FolderMoved when Model.Folder is { } mine && e.Folder is { } renamed && mine.IsOrIsUnder(renamed):
                RefreshInfo(); // the breadcrumb and file path changed
                return;

            case ChangeKind.ListRemoved when IsDraft && ReferenceEquals(e.List, _draftList):
            case ChangeKind.ProjectRemoved when IsDraft && ReferenceEquals(e.Project, _draftList?.Project):
                MarkDeleted($"The list this {Noun} was going to be created in is gone. The editor is read-only.");
                return;

            case ChangeKind.ItemChanged when ReferenceEquals(e.Item, Model):
                if (e.IsDerived)
                {
                    FollowDerivedDone(); // the milestone followed its tasks; nothing the user could have typed changed
                }
                else if (!_saving)
                {
                    // Changed in-app but not by this editor (tree rename, list page, MCP).
                    OnChangedElsewhere(null, "This item was changed outside the editor.");
                }

                return;

            case ChangeKind.ItemChanged when e.PreviousItem is not null && ReferenceEquals(e.PreviousItem, Model):
                OnChangedElsewhere(e.Item, "This item was changed on disk.");
                return;

            case ChangeKind.ItemRemoved when ReferenceEquals(e.Item, Model):
                MarkDeleted(e.IsExternal ? "This item was deleted on disk. The editor is read-only." : "This item was deleted. The editor is read-only.");
                return;

            case ChangeKind.ItemMoved when ReferenceEquals(e.PreviousItem, Model):
                MarkDeleted($"This item was moved to '{e.List}'. The editor is read-only.");
                return;

            case ChangeKind.ItemAdded when IsDeleted && e.Item is not null && SamePlace(e.Item):
                // The file came back (undo of a delete in Explorer, for instance).
                IsDeleted = false;
                Rebind(e.Item);
                _owner.SelectPath($"{_projectName}/{_listName}/{Model.Id}");
                FocusEditor();
                return;
        }

        if ((ReferenceEquals(e.List, CurrentList) || ReferenceEquals(e.PreviousList, CurrentList)) && CurrentList is not null
            && e.Kind is ChangeKind.ItemAdded or ChangeKind.ItemChanged or ChangeKind.ItemRemoved or ChangeKind.ItemMoved)
        {
            RefreshParentOptions();
            RefreshDoneState(); // a task may have joined or left this milestone
            RefreshMilestoneTasks();
        }
    }

    private bool ConcernsMyList(Project? project, ItemList? list) => list is null
        ? project is not null && project.Name.Equals(_projectName, StringComparison.OrdinalIgnoreCase)
        : PathGuard.PathComparer.Equals(list.Path, _listPath);

    private bool SamePlace(Item other) =>
        other.Id == Model.Id && other.List is not null && PathGuard.PathComparer.Equals(other.List.Path, _listPath);

    /// <summary>True for the edited instance itself or a reloaded instance of the same item (same list folder and id).</summary>
    public bool IsSameItem(Item other) => ReferenceEquals(other, Model) || SamePlace(other);

    /// <summary>Whether two instances of the item carry the same data (a full reload replaces instances even when nothing changed).</summary>
    private static bool SameContent(Item a, Item b)
    {
        if (a.Title != b.Title || a.Body != b.Body || a.Updated != b.Updated || !a.Tags.SequenceEqual(b.Tags, StringComparer.Ordinal))
        {
            return false;
        }

        return (a, b) switch
        {
            (Issue x, Issue y) => x.Status == y.Status && x.Priority == y.Priority && x.Labels.SequenceEqual(y.Labels, StringComparer.Ordinal),
            (TaskItem x, TaskItem y) => x.Done == y.Done && x.Due == y.Due && x.Priority == y.Priority && x.IsMilestone == y.IsMilestone && x.ParentId == y.ParentId,
            (Note, Note) => ReferenceEquals(a.Folder, b.Folder),
            _ => false,
        };
    }

    /// <summary>After a Reset / StructureChanged: find out whether "our" item still exists, was replaced, or is gone.</summary>
    private void ResolveAfterReload()
    {
        if (_repository is null)
        {
            return;
        }

        Project? project = _repository.FindProject(_projectName);
        ItemList? list = project is null ? null : _repository.FindList(project, _listName);
        if (IsDraft)
        {
            // Nothing of the draft is on disk; it only needs its list to still exist (possibly a reloaded instance).
            if (list is null)
            {
                MarkDeleted($"The list this {Noun} was going to be created in is gone. The editor is read-only.");
            }
            else
            {
                _draftList = list;
                IsDeleted = false;
                RefreshInfo();
                RefreshParentOptions();
            }

            return;
        }

        Item? current = list is null ? null : _repository.FindItem(list, Model.Id);
        if (current is null)
        {
            MarkDeleted("This item is no longer in the data folder. The editor is read-only.");
        }
        else if (ReferenceEquals(current, Model))
        {
            if (IsDeleted)
            {
                IsDeleted = false;
            }

            RefreshInfo();
            RefreshParentOptions();
            RefreshDoneState();
            RefreshMilestoneTasks(); // the reload may have swapped or changed the milestone's tasks
        }
        else
        {
            IsDeleted = false;
            OnChangedElsewhere(current, "This item was changed on disk.");
        }
    }

    private void OnChangedElsewhere(Item? replacement, string message)
    {
        if (replacement is not null && SameContent(Model, replacement))
        {
            // Only the instance changed (full reload); keep the editor's state and follow the new one.
            Model = replacement;
            RefreshInfo();
            RefreshParentOptions();
            IsDirty = ComputeDirty();
            return;
        }

        if (!IsDirty)
        {
            if (replacement is not null)
            {
                Rebind(replacement);
            }
            else
            {
                LoadFromModel();
            }

            return;
        }

        _replacement = replacement;
        ExternalChangeText = message;
        HasExternalChange = true;
        CancelAutosave();
    }

    private void MarkDeleted(string message)
    {
        CancelAutosave();
        HasExternalChange = false;
        _replacement = null;
        DeletedText = message;
        IsDeleted = true;
    }

    /// <summary>Points the editor at a reloaded instance of the same item and shows its content.</summary>
    private void Rebind(Item replacement)
    {
        Model = replacement;
        HasExternalChange = false;
        _replacement = null;
        LoadFromModel();
    }

    private void RefreshParentOptions()
    {
        if (!ShowsParentPicker)
        {
            return;
        }

        _loading = true;
        try
        {
            RebuildParentOptions(Parent?.Id);
        }
        finally
        {
            _loading = false;
        }
    }

    // ----- settings -----------------------------------------------------------------------------

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e) => _dispatcher.Post(() =>
    {
        if (_disposed)
        {
            return;
        }

        _syncingSettings = true;
        try
        {
            if (e.Contains(nameof(AppSettings.Autosave)))
            {
                Autosave = e.Current.Autosave;
            }

            if (e.Contains(nameof(AppSettings.SpellCheck)))
            {
                SpellCheck = e.Current.SpellCheck;
            }
        }
        finally
        {
            _syncingSettings = false;
        }
    });

    // ----- plumbing -----------------------------------------------------------------------------

    private async Task RunAsync(string action, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed", action);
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
            _logger.LogError(ex, "{Action} failed", action);
            _owner.ShowMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _previewCts?.Cancel();
        CancelAutosave();
        if (_repository is not null)
        {
            _repository.Changed -= OnRepositoryChanged;
        }

        _settings.Changed -= OnSettingsChanged;
        Labels.CollectionChanged -= OnChipsChanged;
        Tags.CollectionChanged -= OnChipsChanged;
        _owner.SetEditorState(null, false);
    }
}
