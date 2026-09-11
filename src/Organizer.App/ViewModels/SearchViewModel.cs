using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Organizer.App.Services;
using Organizer.Core.Search;

namespace Organizer.App.ViewModels;

/// <summary>
/// The search box in the title bar: live suggestions while typing (debounced), Enter opens the
/// single hit or the results page, choosing a suggestion opens that item.
/// </summary>
public sealed partial class SearchViewModel : ObservableObject
{
    /// <summary>Hits shown in the suggestion list.</summary>
    public const int SuggestionLimit = 8;

    /// <summary>Pause after the last keystroke before the suggestions are refreshed.</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);

    private readonly IWorkspaceService _workspace;
    private readonly MainViewModel _owner;
    private readonly ILogger<SearchViewModel> _logger;
    private CancellationTokenSource? _pending;

    public SearchViewModel(IWorkspaceService workspace, MainViewModel owner, ILogger<SearchViewModel> logger)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Text in the box (the view pushes it here on every keystroke).</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = "";

    public ObservableCollection<SearchResultVm> Suggestions { get; } = [];

    /// <summary>Called on every keystroke; refreshes <see cref="Suggestions"/> once typing pauses.</summary>
    public void TextTyped(string text)
    {
        Text = text ?? "";
        CancelPending();
        if (SearchQuery.Parse(Text).IsEmpty)
        {
            Suggestions.Clear();
            return;
        }

        var cts = _pending = new CancellationTokenSource();
        _ = RefreshSuggestionsAsync(Text, cts.Token);
    }

    /// <summary>A suggestion was chosen: open the item and clear the box.</summary>
    public void Open(SearchResultVm result)
    {
        ArgumentNullException.ThrowIfNull(result);
        CancelPending();
        Suggestions.Clear();
        Text = "";
        _owner.OpenItem(result.Item);
    }

    /// <summary>Enter without a chosen suggestion: a single hit opens directly, anything else shows the results page.</summary>
    public async Task SubmitAsync(string text)
    {
        CancelPending();
        Suggestions.Clear();
        string query = (text ?? "").Trim();
        if (SearchQuery.Parse(query).IsEmpty)
        {
            return;
        }

        try
        {
            IReadOnlyList<SearchHit> hits = await Task.Run(() => Run(query, 2));
            if (hits.Count == 1)
            {
                _owner.OpenItem(hits[0].Item);
                return;
            }

            await _owner.ShowSearchResultsAsync(query);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Search for {Query} failed", query);
            _owner.ShowMessage(Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error, "Search failed", ex.Message);
        }
    }

    private async Task RefreshSuggestionsAsync(string text, CancellationToken ct)
    {
        try
        {
            await Task.Delay(Debounce, ct);
            IReadOnlyList<SearchHit> hits = await Task.Run(() => Run(text, SuggestionLimit), ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            Suggestions.Clear();
            foreach (SearchHit hit in hits)
            {
                Suggestions.Add(new SearchResultVm(hit));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Search suggestions for {Query} failed", text);
        }
    }

    private IReadOnlyList<SearchHit> Run(string text, int limit)
    {
        ISearchService? search = _workspace.Search;
        return search is null ? [] : search.Search(SearchQuery.Parse(text) with { Limit = limit });
    }

    private void CancelPending()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
    }
}
