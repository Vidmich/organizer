using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Organizer.App.Services;
using Organizer.Core.History;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// View model of <see cref="Views.HistoryPage"/>: the versions of one issue or task, newest first,
/// with what changed in each; the selected one shows its fields and body and can be restored. The
/// history is read when the page opens (never at startup) and again whenever the item changes.
/// Disposed when the page is navigated away from.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _owner;
    private readonly IUiDispatcher _dispatcher;
    private readonly IOrganizerRepository? _repository;
    private string _listPath;
    private int _id;
    private int _loads;
    private bool _disposed;

    public HistoryViewModel(ItemHistoryTarget target, IWorkspaceService workspace, MainViewModel owner, IUiDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(workspace);
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _repository = workspace.Repository;
        Item = target.Item;
        _listPath = Item.List?.Path ?? "";
        _id = Item.Id;
        RefreshInfo();
        if (_repository is not null)
        {
            _repository.Changed += OnRepositoryChanged;
        }
    }

    /// <summary>The item; replaced by its new instance when its file is reloaded.</summary>
    public Item Item { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    [ObservableProperty]
    public partial string IdText { get; private set; } = "";

    /// <summary>"Work / Bugs · 4 versions".</summary>
    [ObservableProperty]
    public partial string Subtitle { get; private set; } = "";

    [ObservableProperty]
    public partial string Glyph { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<HistoryVersionVm> Versions { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial HistoryVersionVm? SelectedVersion { get; set; }

    public bool HasSelection => SelectedVersion is not null;

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>The item was deleted or moved away while the page was open.</summary>
    [ObservableProperty]
    public partial bool IsGone { get; private set; }

    /// <summary>Reads the history again; the selection stays on the same version when it is still there.</summary>
    public async Task LoadAsync()
    {
        if (_repository is null || IsGone)
        {
            return;
        }

        int load = ++_loads;
        IsLoading = true;
        try
        {
            IReadOnlyList<HistoryEntry> entries;
            try
            {
                entries = await _repository.ReadHistoryAsync(Item);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _owner.ShowMessage(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, "History could not be read", ex.Message);
                return;
            }

            if (_disposed || load != _loads)
            {
                return; // the page closed, or a newer load is under way
            }

            DateTimeOffset? selected = SelectedVersion?.Entry.At;
            Versions = entries.Select((e, i) => new HistoryVersionVm(this, e, isNewest: i == 0)).ToList();
            SelectedVersion = Versions.FirstOrDefault(v => !v.IsNewest && v.Entry.At == selected) ?? Versions.FirstOrDefault();
            RefreshInfo();
        }
        finally
        {
            if (load == _loads)
            {
                IsLoading = false;
            }
        }
    }

    private void RefreshInfo()
    {
        Glyph = TreeGlyphs.ForItem(Item);
        Title = $"History of {ItemTexts.Name(Item)}";
        IdText = ItemTexts.Number(Item);
        string location = Item.List is { } list ? $"{list.Project.Name} / {list.Name}" : "";
        Subtitle = IsGone ? "This item no longer exists here (deleted or moved)."
            : Versions.Count == 0 ? location
            : $"{location} · {HistoryTexts.Count(Versions.Count)}";
    }

    /// <summary>Brings the selected (or given) version back after asking; the history then shows the new version on top.</summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task Restore(HistoryVersionVm? version)
    {
        version ??= SelectedVersion;
        if (version is null || !version.CanRestore || IsGone)
        {
            return;
        }

        if (await _owner.RestoreVersionAsync(Item, version.Entry))
        {
            SelectedVersion = null; // the restored version is the newest one now
            await LoadAsync();
        }
    }

    private bool CanRestore(HistoryVersionVm? version) => (version ?? SelectedVersion) is { CanRestore: true } && !IsGone;

    /// <summary>"Back to the item": its page, with its node selected.</summary>
    [RelayCommand]
    private void OpenItem()
    {
        if (!IsGone)
        {
            _owner.OpenItem(Item);
        }
    }

    private bool IsThisItem(Item? other) =>
        other is not null && (ReferenceEquals(other, Item)
            || (other.Id == _id && other.List is { } list && PathGuard.PathComparer.Equals(list.Path, _listPath)));

    private void OnRepositoryChanged(object? sender, RepositoryChangedEventArgs e)
    {
        bool relevant = e.Kind switch
        {
            ChangeKind.ItemChanged or ChangeKind.ItemAdded or ChangeKind.ItemRemoved => IsThisItem(e.Item),
            ChangeKind.ItemMoved => ReferenceEquals(e.PreviousItem, Item),
            ChangeKind.ItemsReordered or ChangeKind.ListsReordered or ChangeKind.ProjectAdded or ChangeKind.ListAdded => false,
            ChangeKind.FolderAdded or ChangeKind.FolderRenamed or ChangeKind.FolderMoved or ChangeKind.FolderRemoved or ChangeKind.FolderChanged => false,
            _ => true, // a reload, or a list or project renamed, moved or removed
        };
        if (!relevant)
        {
            return;
        }

        Item? moved = e.Kind == ChangeKind.ItemMoved ? e.Item : null;
        _dispatcher.Post(() =>
        {
            if (_disposed || _repository is null)
            {
                return;
            }

            // Follow the item: moved (its history went along), still in its list (perhaps renamed),
            // or reloaded as a new instance in the same place. Otherwise it is gone.
            Item? current = moved
                ?? (Item.List is { } list && list.Items.Contains(Item) ? Item : null)
                ?? (_repository.Projects.SelectMany(p => p.Lists).FirstOrDefault(l => PathGuard.PathComparer.Equals(l.Path, _listPath)) is { } same
                    ? _repository.FindItem(same, _id)
                    : null);
            if (current?.List is not { } owner)
            {
                IsGone = true;
                RestoreCommand.NotifyCanExecuteChanged();
                RefreshInfo();
                return;
            }

            Item = current;
            _listPath = owner.Path;
            _id = current.Id;
            _ = LoadAsync();
        });
    }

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
}

/// <summary>One version on the history page.</summary>
public sealed class HistoryVersionVm
{
    public HistoryVersionVm(HistoryViewModel owner, HistoryEntry entry, bool isNewest)
    {
        Owner = owner;
        Entry = entry;
        IsNewest = isNewest;
        Header = HistoryTexts.Header(entry);
        Note = HistoryTexts.Note(entry);
        Glyph = HistoryTexts.Glyph(entry);
        Changes = HistoryTexts.Changes(entry);
        TimeText = ListOptions.Relative(entry.At);
        TimeToolTip = ListOptions.Exact(entry.At);
        try
        {
            Item version = entry.ToItem();
            VersionTitle = ItemTexts.Name(version);
            Fields = HistoryTexts.Fields(version);
            Body = version.Body;
        }
        catch (Organizer.Core.Markdown.FrontMatterSerializer.FrontMatterFormatException)
        {
            VersionTitle = "(unreadable version)";
            Fields = "";
            Body = entry.Text;
        }
    }

    public HistoryViewModel Owner { get; }

    public HistoryEntry Entry { get; }

    /// <summary>The current version: nothing to restore.</summary>
    public bool IsNewest { get; }

    public bool CanRestore => !IsNewest;

    public string Header { get; }

    public string Note { get; }

    public bool HasNote => Note.Length > 0;

    public string Glyph { get; }

    public IReadOnlyList<string> Changes { get; }

    public bool HasChanges => Changes.Count > 0;

    /// <summary>"3 min ago"; the exact time is the tooltip.</summary>
    public string TimeText { get; }

    public string TimeToolTip { get; }

    public string VersionTitle { get; }

    public string Fields { get; }

    public string Body { get; }

    public bool HasBody => Body.Length > 0;
}
