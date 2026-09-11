using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Organizer.App.Views;

/// <summary>Stand-in for the list view (07), item editor (08) and settings page (09). Navigated to with a <see cref="PlaceholderContent"/>.</summary>
public sealed partial class PlaceholderPage : Page
{
    public PlaceholderPage()
    {
        InitializeComponent();
    }

    public PlaceholderContent Model { get; private set; } = new("", "", "", "");

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Model = e.Parameter as PlaceholderContent ?? Model;
        Bindings.Update();
    }
}
