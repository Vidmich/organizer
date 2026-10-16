using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Organizer.App.Services;
using Organizer.App.ViewModels;
using Organizer.Core.Model;

namespace Organizer.App.Views;

/// <summary>
/// The archived projects: navigated to with <see cref="ArchivedProjectsTarget"/> for the list of
/// them, or with an <see cref="ArchivedProject"/> for that project's own page. The
/// <see cref="ArchivedProjectsViewModel"/> lives as long as the page is on screen.
/// </summary>
public sealed partial class ArchivedProjectsPage : Page, INavigationGuard
{
    private ArchivedProjectsViewModel? _viewModel;

    public ArchivedProjectsPage()
    {
        InitializeComponent();
    }

    /// <summary>Set in <see cref="OnNavigatedTo"/>, before the bindings run.</summary>
    public ArchivedProjectsViewModel ViewModel => _viewModel!;

    public bool HasUnsavedChanges => false;

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    /// <summary>The same archived project (by name) or the same list page.</summary>
    public bool IsShowing(object target) => target switch
    {
        ArchivedProject project => _viewModel?.Single is { } single && single.Name.Equals(project.Name, StringComparison.OrdinalIgnoreCase),
        ArchivedProjectsTarget => _viewModel is { IsList: true },
        _ => false,
    };

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _viewModel = ActivatorUtilities.CreateInstance<ArchivedProjectsViewModel>(App.Current.Services, e.Parameter ?? ArchivedProjectsTarget.Instance);
        Bindings.Update();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _viewModel?.Dispose();
    }

    private void ProjectsView_ItemClick(object sender, ItemClickEventArgs e) =>
        _viewModel?.OpenCommand.Execute(e.ClickedItem as ArchivedProjectVm);
}
