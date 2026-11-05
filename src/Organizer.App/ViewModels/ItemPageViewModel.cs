using System.Collections.ObjectModel;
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
    private readonly ActionReporter _actions;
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
        _actions = new ActionReporter(_logger, (severity, title, message) => _owner.ShowMessage(severity, title, message));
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

    /// <summary>"Project / List" (with the folder of a note), or "Project / List · new task" for a draft.</summary>
    [ObservableProperty]
    public partial string Breadcrumb { get; set; } = "";

    /// <summary>"#12" in front of the title, apart from the editable box; empty for a draft (no number yet).</summary>
    [ObservableProperty]
    public partial string IdText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasIdText { get; set; }

    [ObservableProperty]
    public partial string IdToolTip { get; set; } = "";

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
    [NotifyPropertyChangedFor(nameof(CanShowHistory))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowHistoryCommand))]
    public partial bool IsDraft { get; private set; }

    /// <summary>Issues and tasks that exist (not drafts) have a history page.</summary>
    public bool CanShowHistory => !IsDraft && MainViewModel.HasHistory(Model);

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
            IdText = "";
            IdToolTip = "";
            CreatedText = "Not saved yet";
            UpdatedText = "Saving creates the file";
        }
        else
        {
            Breadcrumb = Model.List is null ? "" : location;
            IdText = ItemTexts.Number(Model);
            IdToolTip = ItemTexts.NumberTooltip(Model);
            CreatedText = $"Created {ListOptions.Relative(Model.Created)} ({ListOptions.Exact(Model.Created)})";
            UpdatedText = $"Updated {ListOptions.Relative(Model.Updated)} ({ListOptions.Exact(Model.Updated)})";
        }

        HasIdText = IdText.Length > 0;
        FilePath = Model.FilePath;
        FileName =Model.FilePath.Length == 0 ? "" : Path.GetFileName(Model.FilePath);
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

    // ----- loading helpers ----------------------------------------------------------------------

    private static void ReplaceAll(ObservableCollection<string> target, IEnumerable<string> source)
    {
        target.Clear();
        foreach (string s in source)
        {
            target.Add(s);
        }
    }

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

    /// <summary>"Show history" in the More menu: the item's versions (the page asks to save unsaved changes first).</summary>
    [RelayCommand(CanExecute = nameof(CanShowHistory))]
    private Task ShowHistory() => _owner.ShowHistoryAsync(Model);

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

    private Task RunAsync(string action, Func<Task> work) => _actions.RunAsync(action, work);

    private void Run(string action, Action work) => _actions.Run(action, work);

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
