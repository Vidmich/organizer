using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Organizer.App.Services;
using Organizer.Core.Model;
using Organizer.Core.Search;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// View model of <see cref="Views.ProjectPage"/>: what a project contains (its lists with counts,
/// description, folder) and a search over its items only — the global search with a fixed
/// <c>project:</c> filter, results grouped by list. Follows the repository so counts and results
/// stay current; disposed when the page is navigated away from.
/// </summary>
public sealed partial class ProjectPageViewModel : ObservableObject, IDisposable
{
    /// <summary>Upper bound for the result list; nobody scrolls further.</summary>
    public const int ResultLimit = 500;

    /// <summary>Pause after the last keystroke before the results are refreshed.</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);

    private static readonly TimeSpan RefreshDelay = TimeSpan.FromMilliseconds(300);

    private readonly IWorkspaceService _workspace;
    private readonly MainViewModel _owner;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<ProjectPageViewModel> _logger;
    private readonly IOrganizerRepository? _repository;
    private CancellationTokenSource? _pending;
    private CancellationTokenSource? _refresh;
    private bool _disposed;

    public ProjectPageViewModel(Project project, IWorkspaceService workspace, MainViewModel owner, IUiDispatcher dispatcher, ILogger<ProjectPageViewModel> logger)
    {
        Project = project ?? throw new ArgumentNullException(nameof(project));
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        Glyph = project.IsDefault ? TreeGlyphs.DefaultProject : TreeGlyphs.Project;
        RefreshInfo();

        _repository = workspace.Repository;
        if (_repository is not null)
        {
            _repository.Changed += OnRepositoryChanged;
        }
    }

    public Project Project { get; }

    public string Glyph { get; }

    /// <summary>The Archive button: every project but the default one.</summary>
    public bool CanArchive => !Project.IsDefault;

    // ----- project information ------------------------------------------------------------------

    [ObservableProperty]
    public partial string Name { get; private set; } = "";

    [ObservableProperty]
    public partial string FolderPath { get; private set; } = "";

    [ObservableProperty]
    public partial string CreatedText { get; private set; } = "";

    /// <summary>Body of <c>_project.md</c>, as text.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDescription))]
    public partial string Description { get; private set; } = "";

    public bool HasDescription => Description.Length > 0;

    /// <summary>"3 lists · 15 items · 4 open issues · 2 open tasks".</summary>
    [ObservableProperty]
    public partial string SummaryText { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<ProjectListVm> Lists { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasLists { get; private set; }

    /// <summary>Placeholder of the search box: "Search in Demo".</summary>
    public string SearchPlaceholder => $"Search in {Name} (Ctrl+F)";

    private void RefreshInfo()
    {
        Name = Project.Name;
        FolderPath = Project.Path;
        CreatedText = Project.Created == default ? "" : $"Created {ListOptions.Relative(Project.Created)} ({ListOptions.Exact(Project.Created)})";
        Description = Project.Description.Trim();

        var lists = Project.Lists
            .OrderBy(l => l.Order)
            .ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(l => new ProjectListVm(this, l))
            .ToList();
        Lists = lists;
        HasLists = lists.Count > 0;

        int items = Project.Lists.Sum(l => l.Items.Count);
        int openIssues = Project.Lists.SelectMany(l => l.Items).OfType<Issue>().Count(i => !i.IsClosed);
        int openTasks = Project.Lists.SelectMany(l => l.Items).OfType<TaskItem>().Count(t => !t.Done && !t.IsMilestone);
        var parts = new List<string> { Plural(lists.Count, "list"), Plural(items, "item") };
        if (openIssues > 0)
        {
            parts.Add(Plural(openIssues, "open issue"));
        }

        if (openTasks > 0)
        {
            parts.Add(Plural(openTasks, "open task"));
        }

        SummaryText = string.Join(" · ", parts);
        OnPropertyChanged(nameof(SearchPlaceholder));
    }

    // ----- search ---------------------------------------------------------------------------------

    /// <summary>Text in the search box; the same syntax as the global search (terms, <c>#id</c>, <c>type:</c>, <c>status:</c>, ...).</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    /// <summary>True while a query is shown instead of the overview.</summary>
    [ObservableProperty]
    public partial bool IsSearching { get; private set; }

    /// <summary>Hits grouped by list, in rank order.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SearchGroupVm> Groups { get; private set; } = [];

    [ObservableProperty]
    public partial string ResultCountText { get; private set; } = "";

    [ObservableProperty]
    public partial bool NoResults { get; private set; }

    partial void OnSearchTextChanged(string value)
    {
        CancelPending();
        if (SearchQuery.Parse(value).IsEmpty)
        {
            IsSearching = false;
            Groups = [];
            NoResults = false;
            ResultCountText = "";
            return;
        }

        IsSearching = true;
        var cts = _pending = new CancellationTokenSource();
        _ = RunLaterAsync(Debounce, cts.Token);
    }

    /// <summary>Enter in the search box: a single hit opens directly.</summary>
    public void SubmitSearch()
    {
        CancelPending();
        RunSearch();
        if (Groups.Count == 1 && Groups[0].Count == 1)
        {
            _owner.OpenItem(Groups[0][0].Item);
        }
    }

    /// <summary>Runs the current query, restricted to this project.</summary>
    public void RunSearch()
    {
        if (!IsSearching)
        {
            return;
        }

        try
        {
            ISearchService? search = _workspace.Search;
            SearchQuery query = SearchQuery.Parse(SearchText) with { Project = Project.Name, Limit = ResultLimit };
            IReadOnlyList<SearchHit> hits = search is null ? [] : search.Search(query);

            var groups = new List<SearchGroupVm>();
            foreach (IGrouping<string, SearchHit> group in hits.GroupBy(h => h.List?.Name ?? ""))
            {
                ListType type = group.First().List?.Type ?? ListType.Notes;
                groups.Add(new SearchGroupVm(group.Key, TreeGlyphs.ForList(type), group.Select(h => new SearchResultVm(h))));
            }

            Groups = groups;
            NoResults = hits.Count == 0;
            ResultCountText = hits.Count switch
            {
                0 => "No results",
                1 => "1 result",
                >= ResultLimit => $"First {ResultLimit} results",
                _ => $"{hits.Count} results",
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Search for {Query} in {Project} failed", SearchText, Project.Name);
            Groups = [];
            NoResults = true;
            ResultCountText = "Search failed";
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    [RelayCommand]
    private void Open(SearchResultVm? result)
    {
        if (result is not null)
        {
            _owner.OpenItem(result.Item);
        }
    }

    [RelayCommand]
    private void OpenList(ProjectListVm? list)
    {
        if (list is not null)
        {
            _owner.ShowList(list.Model);
        }
    }

    /// <summary>Puts the project away (after asking); see <see cref="MainViewModel.ArchiveProjectAsync"/>.</summary>
    [RelayCommand]
    private Task Archive() => _owner.ArchiveProjectAsync(Project);

    /// <summary>"New list ▸ Issues / Tasks / Notes"; the parameter is the <see cref="ListType"/> name.</summary>
    [RelayCommand]
    private Task NewList(string type) =>
        _owner.NewListAsync(Project, Enum.TryParse(type, ignoreCase: true, out ListType parsed) ? parsed : ListType.Notes);

    // ----- following the repository ---------------------------------------------------------------

    private void OnRepositoryChanged(object? sender, RepositoryChangedEventArgs e) => _dispatcher.Post(() =>
    {
        if (_disposed)
        {
            return;
        }

        _refresh?.Cancel();
        var cts = _refresh = new CancellationTokenSource();
        _ = RefreshLaterAsync(cts.Token);
    });

    private async Task RefreshLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(RefreshDelay, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!_disposed)
        {
            RefreshInfo();
            RunSearch();
        }
    }

    private async Task RunLaterAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!_disposed && !ct.IsCancellationRequested)
        {
            RunSearch();
        }
    }

    private void CancelPending()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPending();
        _refresh?.Cancel();
        if (_repository is not null)
        {
            _repository.Changed -= OnRepositoryChanged;
        }
    }
}

/// <summary>One list of the project on the project page: name, kind and counts.</summary>
public sealed class ProjectListVm
{
    public ProjectListVm(ProjectPageViewModel owner, ItemList list)
    {
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Model = list ?? throw new ArgumentNullException(nameof(list));
        Name = list.Name;
        Glyph = TreeGlyphs.ForList(list.Type);
        TypeName = list.Type switch
        {
            ListType.Issues => "Issues",
            ListType.Tasks => "Tasks",
            _ => "Notes",
        };
        CountText = list.Type switch
        {
            ListType.Issues => WithOpen(list.Items.Count, "issue", list.Items.OfType<Issue>().Count(i => !i.IsClosed)),
            ListType.Tasks => WithOpen(list.Items.Count(i => i is TaskItem { IsMilestone: false }), "task", list.Items.OfType<TaskItem>().Count(t => !t.Done && !t.IsMilestone)),
            _ => Plural(list.Items.Count, "note"),
        };
    }

    /// <summary>The page; the card's click runs its <see cref="ProjectPageViewModel.OpenListCommand"/>.</summary>
    public ProjectPageViewModel Owner { get; }

    public ItemList Model { get; }

    public string Name { get; }

    public string Glyph { get; }

    public string TypeName { get; }

    /// <summary>"5 issues · 2 open", "3 notes".</summary>
    public string CountText { get; }

    private static string WithOpen(int total, string noun, int open) => total == 0 ? $"No {noun}s" : $"{Plural(total, noun)} · {open} open";

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
