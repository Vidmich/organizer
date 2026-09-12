using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Organizer.App.Services;
using Organizer.App.ViewModels;
using Organizer.Core.Model;
using Windows.System;

namespace Organizer.App.Views;

/// <summary>
/// Shows one project: its lists, description and folder, plus a search over its items. Navigated
/// to with the <see cref="Project"/> as parameter; the <see cref="ProjectPageViewModel"/> lives as
/// long as the page is on screen.
/// </summary>
public sealed partial class ProjectPage : Page, IFindTarget
{
    private ProjectPageViewModel? _viewModel;

    public ProjectPage()
    {
        InitializeComponent();
    }

    /// <summary>Set in <see cref="OnNavigatedTo"/>, before the bindings run.</summary>
    public ProjectPageViewModel ViewModel => _viewModel!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not Project project)
        {
            throw new ArgumentException("ProjectPage needs a Project as navigation parameter.", nameof(e));
        }

        _viewModel = ActivatorUtilities.CreateInstance<ProjectPageViewModel>(App.Current.Services, project);
        Bindings.Update();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _viewModel?.Dispose();
    }

    /// <summary>Ctrl+F: the project search box.</summary>
    public bool FocusFind()
    {
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.SelectAll();
        return true;
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                _viewModel?.SubmitSearch();
                break;
            case VirtualKey.Escape when SearchBox.Text.Length > 0:
                e.Handled = true;
                _viewModel?.ClearSearchCommand.Execute(null);
                break;
        }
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
