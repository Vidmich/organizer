using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Organizer.App.ViewModels;

namespace Organizer.App;

/// <summary>Functions for <c>x:Bind</c> expressions.</summary>
public static class BindingHelpers
{
    public static Visibility VisibleWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility VisibleUnless(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>Picks the tree template by node kind.</summary>
public sealed partial class TreeNodeTemplateSelector : DataTemplateSelector
{
    public DataTemplate? ProjectTemplate { get; set; }

    public DataTemplate? ListTemplate { get; set; }

    public DataTemplate? ItemTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        ProjectNodeVm => ProjectTemplate,
        ListNodeVm => ListTemplate,
        ItemNodeVm => ItemTemplate,
        _ => base.SelectTemplateCore(item),
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
