using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.ViewModels;
using Windows.UI.Text;

namespace Organizer.App;

/// <summary>Functions for <c>x:Bind</c> expressions.</summary>
public static class BindingHelpers
{
    public static Visibility VisibleWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility VisibleUnless(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Dims finished rows (closed issues, done tasks).</summary>
    public static double DimWhen(bool value) => value ? 0.55 : 1.0;

    public static FontWeight BoldWhen(bool value) => value ? FontWeights.SemiBold : FontWeights.Normal;

    public static TextDecorations StrikeWhen(bool value) => value ? TextDecorations.Strikethrough : TextDecorations.None;

    /// <summary>A star column when <paramref name="value"/> is true, a collapsed one otherwise.</summary>
    public static GridLength StarWhen(bool value) => value ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

    /// <summary>The accent colour while <paramref name="value"/> is true (a drop target), otherwise transparent.</summary>
    public static Brush AccentWhen(bool value) => value ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : Transparent;

    private static readonly Brush Transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
}

/// <summary>Picks the row template of the list page by row type.</summary>
public sealed partial class ListRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? IssueTemplate { get; set; }

    public DataTemplate? TaskTemplate { get; set; }

    public DataTemplate? NoteTemplate { get; set; }

    public DataTemplate? FolderTemplate { get; set; }

    public DataTemplate? GroupHeaderTemplate { get; set; }

    public DataTemplate? SubTaskTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        IssueRowVm => IssueTemplate,
        TaskRowVm => TaskTemplate,
        SubTaskRowVm => SubTaskTemplate,
        NoteRowVm => NoteTemplate,
        FolderRowVm => FolderTemplate,
        TaskGroupHeaderVm => GroupHeaderTemplate,
        _ => base.SelectTemplateCore(item),
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

/// <summary>Picks the template of a row in the tasks pane of a milestone's page.</summary>
public sealed partial class MilestoneRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? TaskTemplate { get; set; }

    public DataTemplate? SubTaskTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        MilestoneTaskVm => TaskTemplate,
        MilestoneSubTaskVm => SubTaskTemplate,
        _ => base.SelectTemplateCore(item),
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

/// <summary>Picks the tree template by node kind.</summary>
public sealed partial class TreeNodeTemplateSelector : DataTemplateSelector
{
    public DataTemplate? ProjectTemplate { get; set; }

    public DataTemplate? ListTemplate { get; set; }

    public DataTemplate? FolderTemplate { get; set; }

    public DataTemplate? ItemTemplate { get; set; }

    public DataTemplate? NewItemTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        ProjectNodeVm => ProjectTemplate,
        ListNodeVm => ListTemplate,
        FolderNodeVm => FolderTemplate,
        ItemNodeVm => ItemTemplate,
        NewItemNodeVm => NewItemTemplate,
        _ => base.SelectTemplateCore(item),
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
