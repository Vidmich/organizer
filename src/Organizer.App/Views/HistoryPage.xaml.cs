using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Organizer.App.Services;
using Organizer.App.ViewModels;
using Organizer.Core.Storage;

namespace Organizer.App.Views;

/// <summary>
/// The history of an issue or task, navigated to with an <see cref="ItemHistoryTarget"/>. The
/// <see cref="HistoryViewModel"/> lives as long as the page is on screen.
/// </summary>
public sealed partial class HistoryPage : Page, INavigationGuard
{
    private HistoryViewModel? _viewModel;

    public HistoryPage()
    {
        InitializeComponent();
    }

    /// <summary>Set in <see cref="OnNavigatedTo"/>, before the bindings run.</summary>
    public HistoryViewModel ViewModel => _viewModel!;

    public bool HasUnsavedChanges => false;

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    /// <summary>The history of the same item (same list folder and id); an item itself is another page.</summary>
    public bool IsShowing(object target) =>
        target is ItemHistoryTarget { Item: var item } && _viewModel?.Item is { } shown
        && item.Id == shown.Id && item.List is { } list && shown.List is { } own && PathGuard.PathComparer.Equals(list.Path, own.Path);

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _viewModel = ActivatorUtilities.CreateInstance<HistoryViewModel>(App.Current.Services, (ItemHistoryTarget)e.Parameter);
        Bindings.Update();
        await _viewModel.LoadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _viewModel?.Dispose();
    }

    private void VersionsView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is not null && VersionsView.SelectedItem is HistoryVersionVm version)
        {
            _viewModel.SelectedVersion = version;
        }
    }
}
