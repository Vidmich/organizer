using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Organizer.App.Services;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

/// <summary>Settings (Ctrl+,). The <see cref="SettingsViewModel"/> lives as long as the page is shown.</summary>
public sealed partial class SettingsPage : Page, INavigationGuard
{
    private SettingsViewModel? _viewModel;

    public SettingsPage()
    {
        InitializeComponent();
    }

    /// <summary>Set in <see cref="OnNavigatedTo"/>, before the bindings run.</summary>
    public SettingsViewModel ViewModel => _viewModel!;

    /// <summary>Every change is saved immediately, so there is never anything to lose.</summary>
    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    public bool HasUnsavedChanges => false;

    public bool IsShowing(object target) => target is NavigationService.SettingsTarget;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _viewModel = ActivatorUtilities.CreateInstance<SettingsViewModel>(App.Current.Services);
        Bindings.Update();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _viewModel?.Dispose();
    }
}
