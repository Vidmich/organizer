using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Organizer.App.Services;
using Organizer.Core.Search;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// View model of <see cref="Views.SearchResultsPage"/>: every hit of one query, grouped by
/// project in rank order. Re-runs the query (debounced) when the repository changes, so the page
/// stays current while items are edited elsewhere.
/// </summary>
public sealed partial class SearchResultsViewModel : ObservableObject, IDisposable
{
    /// <summary>Upper bound for the page; nobody scrolls further.</summary>
    public const int ResultLimit = 500;

    private static readonly TimeSpan RefreshDelay = TimeSpan.FromMilliseconds(300);

    private readonly IWorkspaceService _workspace;
    private readonly MainViewModel _owner;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<SearchResultsViewModel> _logger;
    private readonly IOrganizerRepository? _repository;
    private CancellationTokenSource? _refresh;
    private bool _disposed;

    public SearchResultsViewModel(string query, IWorkspaceService workspace, MainViewModel owner, IUiDispatcher dispatcher, ILogger<SearchResultsViewModel> logger)
    {
        Query = query ?? throw new ArgumentNullException(nameof(query));
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _repository = workspace.Repository;
        if (_repository is not null)
        {
            _repository.Changed += OnRepositoryChanged;
        }

        Run();
    }

    /// <summary>The query as typed.</summary>
    public string Query { get; }

    [ObservableProperty]
    public partial IReadOnlyList<SearchGroupVm> Groups { get; private set; } = [];

    [ObservableProperty]
    public partial string CountText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>Re-runs the query against the current index.</summary>
    public void Run()
    {
        try
        {
            ISearchService? search = _workspace.Search;
            IReadOnlyList<SearchHit> hits = search is null ? [] : search.Search(SearchQuery.Parse(Query) with { Limit = ResultLimit });

            var groups = new List<SearchGroupVm>();
            foreach (IGrouping<string, SearchHit> group in hits.GroupBy(h => h.Project?.Name ?? ""))
            {
                bool isDefault = group.First().Project?.IsDefault == true;
                groups.Add(new SearchGroupVm(group.Key, isDefault ? TreeGlyphs.DefaultProject : TreeGlyphs.Project, group.Select(h => new SearchResultVm(h))));
            }

            Groups = groups;
            IsEmpty = hits.Count == 0;
            CountText = hits.Count switch
            {
                0 => "No results",
                1 => "1 result",
                >= ResultLimit => $"First {ResultLimit} results",
                _ => $"{hits.Count} results",
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Search for {Query} failed", Query);
            Groups = [];
            IsEmpty = true;
            CountText = "Search failed";
        }
    }

    [RelayCommand]
    private void Open(SearchResultVm? result)
    {
        if (result is not null)
        {
            _owner.OpenItem(result.Item);
        }
    }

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
            Run();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _refresh?.Cancel();
        if (_repository is not null)
        {
            _repository.Changed -= OnRepositoryChanged;
        }
    }
}
