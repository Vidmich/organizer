using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Organizer.App.Services;
using Organizer.App.ViewModels;
using Windows.System;

namespace Organizer.App.Views;

/// <summary>
/// Full result list of a search (Enter in the title-bar box with more than one hit). Navigated to
/// with a <see cref="NavigationService.SearchTarget"/>; the <see cref="SearchResultsViewModel"/>
/// lives as long as the page is shown.
/// </summary>
public sealed partial class SearchResultsPage : Page, INavigationGuard
{
    private SearchResultsViewModel? _viewModel;

    public SearchResultsPage()
    {
        InitializeComponent();
    }

    /// <summary>Set in <see cref="OnNavigatedTo"/>, before the bindings run.</summary>
    public SearchResultsViewModel ViewModel => _viewModel!;

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    public bool HasUnsavedChanges => false;

    public bool IsShowing(object target) => target is NavigationService.SearchTarget t && _viewModel is not null && t.Query == _viewModel.Query;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not NavigationService.SearchTarget target)
        {
            throw new ArgumentException("SearchResultsPage needs a SearchTarget as navigation parameter.", nameof(e));
        }

        _viewModel = ActivatorUtilities.CreateInstance<SearchResultsViewModel>(App.Current.Services, target.Query);
        Bindings.Update();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _viewModel?.Dispose();
    }

    private void ResultsView_ItemClick(object sender, ItemClickEventArgs e) =>
        _viewModel?.OpenCommand.Execute(e.ClickedItem as SearchResultVm);

    private void ResultsView_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && ResultsView.SelectedItem is SearchResultVm result)
        {
            e.Handled = true;
            _viewModel?.OpenCommand.Execute(result);
        }
    }
}
