using Microsoft.UI.Xaml.Media;
using Organizer.Core.Model;
using Microsoft.UI;
using Windows.UI;

namespace Organizer.App.ViewModels;

/// <summary>A selectable enum value with its display text and colour (statuses, priorities); used by inline combo boxes.</summary>
public abstract class EnumOption
{
    protected EnumOption(string text, Color? color)
    {
        Text = text;
        Color = color ?? Colors.Transparent;
        Brush = color is { } c ? new SolidColorBrush(c) : null;
        Tint = new SolidColorBrush(color is { } t ? Color.FromArgb(0x26, t.R, t.G, t.B) : Colors.Transparent);
        HasBrush = color is not null;
    }

    public string Text { get; }

    /// <summary>The option's colour; transparent for options without one.</summary>
    public Color Color { get; }

    /// <summary>Colour swatch for the option, or null for options without one.</summary>
    public Brush? Brush { get; }

    /// <summary>The colour at 15 % opacity: backgrounds of board columns and cards.</summary>
    public Brush Tint { get; }

    public bool HasBrush { get; }

    public override string ToString() => Text;
}

public sealed class StatusOption : EnumOption
{
    public StatusOption(IssueStatus value, string text, Color color)
        : base(text, color)
    {
        Value = value;
    }

    public IssueStatus Value { get; }
}

public sealed class PriorityOption : EnumOption
{
    public PriorityOption(Priority value, string text, Color color)
        : base(text, color)
    {
        Value = value;
    }

    public Priority Value { get; }
}

/// <summary>Static option lists and formatting helpers shared by the list views.</summary>
public static class ListOptions
{
    public static IReadOnlyList<StatusOption> Statuses { get; } =
    [
        new(IssueStatus.Planned, "Planned", Color.FromArgb(255, 56, 189, 248)),
        new(IssueStatus.Open, "Open", Color.FromArgb(255, 34, 197, 94)),
        new(IssueStatus.InProgress, "In progress", Color.FromArgb(255, 245, 158, 11)),
        new(IssueStatus.Resolved, "Resolved", Color.FromArgb(255, 139, 92, 246)),
        new(IssueStatus.Closed, "Closed", Color.FromArgb(255, 107, 114, 128)),
        new(IssueStatus.Archived, "Archived", Color.FromArgb(255, 168, 162, 158)),
    ];

    public static IReadOnlyList<PriorityOption> Priorities { get; } =
    [
        new(Priority.Low, "Low", Color.FromArgb(255, 96, 165, 250)),
        new(Priority.Medium, "Medium", Color.FromArgb(255, 148, 163, 184)),
        new(Priority.High, "High", Color.FromArgb(255, 251, 146, 60)),
        new(Priority.Critical, "Critical", Color.FromArgb(255, 239, 68, 68)),
    ];

    public static StatusOption ForStatus(IssueStatus value) => Statuses.First(o => o.Value.Equals(value));

    public static PriorityOption ForPriority(Priority value) => Priorities.First(o => o.Value.Equals(value));

    /// <summary>Short human form of a timestamp (see <see cref="DateTexts.Relative"/>).</summary>
    public static string Relative(DateTimeOffset time, DateTimeOffset? now = null) => DateTexts.Relative(time, now ?? DateTimeOffset.Now);

    /// <summary>Due date as "Today", "Tomorrow", ... (see <see cref="DateTexts.Due"/>).</summary>
    public static string DueText(DateOnly? due, DateOnly? today = null) => DateTexts.Due(due, today ?? DateOnly.FromDateTime(DateTime.Today));

    /// <summary>Full timestamp for tooltips.</summary>
    public static string Exact(DateTimeOffset time) => time.ToLocalTime().ToString("f");
}

/// <summary>An entry of the sort drop-down. The comparison orders rows of the list; the view applies it within task groups.</summary>
public sealed class SortOption
{
    public SortOption(string key, string text, Comparison<ItemRowVm> comparison)
    {
        Key = key;
        Text = text;
        Comparison = comparison;
    }

    public string Key { get; }

    public string Text { get; }

    public Comparison<ItemRowVm> Comparison { get; }

    public override string ToString() => Text;
}
