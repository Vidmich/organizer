using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

/// <summary>Start page shown when nothing is selected.</summary>
public sealed partial class HomePage : Page
{
    public HomePage()
    {
        ViewModel = App.Current.Services.GetRequiredService<MainViewModel>();
        InitializeComponent();
    }

    public MainViewModel ViewModel { get; }
}
