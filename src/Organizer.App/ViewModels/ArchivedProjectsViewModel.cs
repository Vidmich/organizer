using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Organizer.App.Services;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// View model of <see cref="Views.ArchivedProjectsPage"/>: either every archived project (most
/// recently archived first) with its archive time and an Unarchive button, or one archived project
/// (<see cref="Single"/>): its name, archive time and an Unarchive button. Follows the repository so
/// the list stays current; disposed when the page is navigated away from.
/// </summary>
public sealed partial class ArchivedProjectsViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _owner;
    private readonly IUiDispatcher _dispatcher;
    private readonly IOrganizerRepository? _repository;
    private bool _disposed;

    /// <param name="target">An <see cref="ArchivedProject"/> for its own page, anything else for the list.</param>
    public ArchivedProjectsViewModel(object? target, IWorkspaceService workspace, MainViewModel owner, IUiDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        Single = target as ArchivedProject;
        _repository = workspace.Repository;
        Refresh();
        if (_repository is not null)
        {
            _repository.Changed += OnRepositoryChanged;
        }
    }

    /// <summary>The project of a single project's page; null on the list page.</summary>
    public ArchivedProject? Single { get; private set; }

    public bool IsSingle => Single is not null;

    public bool IsList => Single is null;

    public string Glyph => IsSingle ? TreeGlyphs.Project : TreeGlyphs.Archive;

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    /// <summary>"Archived 3 days ago (Tuesday, October 13, 2026 9:12 AM)", or "4 archived projects".</summary>
    [ObservableProperty]
    public partial string Subtitle { get; private set; } = "";

    [ObservableProperty]
    public partial string FolderPath { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<ArchivedProjectVm> Projects { get; private set; } = [];

    /// <summary>The list page has nothing to show.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>The single project's page shows a project that is no longer archived (unarchived elsewhere).</summary>
    [ObservableProperty]
    public partial bool IsGone { get; private set; }

    public bool CanUnarchive => IsSingle && !IsGone;

    private void Refresh()
    {
        IReadOnlyList<ArchivedProject> archived = _repository?.ArchivedProjects ?? [];
        if (Single is { } single)
        {
            ArchivedProject? current = archived.FirstOrDefault(p => p.Name.Equals(single.Name, StringComparison.OrdinalIgnoreCase));
            IsGone = current is null;
            Single = current ?? single;
            Title = Single.Name;
            FolderPath = Single.Path;
            Subtitle = IsGone ? "No longer archived" : ArchivedText(Single.ArchivedAt);
            OnPropertyChanged(nameof(CanUnarchive));
            return;
        }

        Title = "Archived Projects";
        Projects = archived.Select(p => new ArchivedProjectVm(this, p)).ToList();
        IsEmpty = Projects.Count == 0;
        Subtitle = Projects.Count switch
        {
            0 => "",
            1 => "1 archived project",
            int n => $"{n} archived projects",
        };
    }

    /// <summary>"Archived 3 days ago (Tuesday, October 13, 2026 9:12 AM)".</summary>
    public static string ArchivedText(DateTimeOffset at) =>
        at == default ? "Archived" : $"Archived {ListOptions.Relative(at)} ({ListOptions.Exact(at)})";

    /// <summary>The Unarchive button of a row (the parameter) or of the single project's page (null).</summary>
    [RelayCommand]
    private Task Unarchive(ArchivedProjectVm? row)
    {
        ArchivedProject? project = row?.Model ?? (IsGone ? null : Single);
        return project is null ? Task.CompletedTask : _owner.UnarchiveProjectAsync(project);
    }

    /// <summary>A row of the list: shows that project's own page.</summary>
    [RelayCommand]
    private void Open(ArchivedProjectVm? row)
    {
        if (row is not null)
        {
            _owner.ShowArchivedProject(row.Model);
        }
    }

    [RelayCommand]
    private void OpenFolder() => ShellLauncher.OpenFolder(FolderPath);

    private void OnRepositoryChanged(object? sender, RepositoryChangedEventArgs e)
    {
        if (e.Kind is ChangeKind.ArchivedProjectsChanged or ChangeKind.Reset)
        {
            _dispatcher.Post(() =>
            {
                if (!_disposed)
                {
                    Refresh();
                }
            });
        }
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

/// <summary>One row of the list of archived projects.</summary>
public sealed class ArchivedProjectVm(ArchivedProjectsViewModel owner, ArchivedProject model)
{
    /// <summary>The page; the row's buttons run its commands.</summary>
    public ArchivedProjectsViewModel Owner { get; } = owner;

    public ArchivedProject Model { get; } = model;

    public string Name => Model.Name;

    public string ArchivedText => ArchivedProjectsViewModel.ArchivedText(Model.ArchivedAt);

    public string Path => Model.Path;
}
