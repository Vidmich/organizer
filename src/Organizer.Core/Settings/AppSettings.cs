using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Settings;

/// <summary>How an issue list is shown: a board with a column per status, or a flat list.</summary>
public enum IssueView
{
    Kanban,
    List,
}

/// <summary>UI theme; <see cref="System"/> follows the Windows setting.</summary>
public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>Main window size and position, restored on start. Immutable so changes are detected by value.</summary>
public sealed record WindowPlacement
{
    public int X { get; init; }

    public int Y { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public bool IsMaximized { get; init; }
}

/// <summary>
/// All persisted application settings. Mutable so the settings page can bind to it; the
/// <see cref="ISettingsService"/> owns the single live instance and detects changes on save.
/// </summary>
public sealed class AppSettings
{
    public const int DefaultMcpPort = 8765;

    /// <summary><c>%USERPROFILE%\Documents\Organizer</c>.</summary>
    public static string DefaultDataPath
    {
        get
        {
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(documents))
            {
                documents = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");
            }

            return Path.Combine(documents, "Organizer");
        }
    }

    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>Absolute path of the data folder. Normalized by <see cref="ISettingsService.SaveAsync"/>.</summary>
    public string DataPath { get; set; } = DefaultDataPath;

    public bool McpEnabled { get; set; }

    /// <summary>Loopback port of the MCP server; see <see cref="SettingsValidator.MinPort"/>/<see cref="SettingsValidator.MaxPort"/>.</summary>
    public int McpPort { get; set; } = DefaultMcpPort;

    /// <summary>
    /// Names of the MCP tools the server must not expose (Settings ▸ MCP server ▸ Tools); every
    /// other tool, including ones added by a newer version, is exposed. Sorted, no duplicates.
    /// </summary>
    public IReadOnlyList<string> McpDisabledTools { get; set; } = [];

    /// <summary>Start with only the tray icon visible.</summary>
    public bool StartMinimized { get; set; }

    /// <summary>Closing the window hides it to the tray instead of exiting.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>The item editor saves on its own two seconds after the last change.</summary>
    public bool Autosave { get; set; }

    /// <summary>The title and body editors underline misspelled words (Windows spell checker) and offer corrections.</summary>
    public bool SpellCheck { get; set; } = true;

    /// <summary>Window placement restored on start; null until the window has been shown once.</summary>
    public WindowPlacement? Window { get; set; }

    /// <summary>Tree node to reselect on start (<c>Project/List/Id</c>), or null.</summary>
    public string? LastSelectedPath { get; set; }

    /// <summary>
    /// Tree nodes (<c>Project</c> or <c>Project/List</c>) the user collapsed; every other project and
    /// list is shown expanded, so new ones start open.
    /// </summary>
    public IReadOnlyList<string> CollapsedPaths { get; set; } = [];

    /// <summary>
    /// Tree nodes the user opened although they start collapsed (done milestones,
    /// <c>Project/List/Id</c>); the counterpart of <see cref="CollapsedPaths"/>.
    /// </summary>
    public IReadOnlyList<string> ExpandedPaths { get; set; } = [];

    /// <summary>How issue lists are shown; the board is the default.</summary>
    public IssueView IssueView { get; set; } = IssueView.Kanban;

    /// <summary>Statuses whose board column is hidden (Kanban ▸ Columns). Archived issues are put away, so their column starts hidden.</summary>
    public IReadOnlyList<IssueStatus> KanbanHiddenColumns { get; set; } = [IssueStatus.Archived];

    private static readonly (string Name, Func<AppSettings, AppSettings, bool> Same)[] Properties =
    [
        (nameof(Theme), (a, b) => a.Theme == b.Theme),
        (nameof(DataPath), (a, b) => PathGuard.PathComparer.Equals(a.DataPath, b.DataPath)),
        (nameof(McpEnabled), (a, b) => a.McpEnabled == b.McpEnabled),
        (nameof(McpPort), (a, b) => a.McpPort == b.McpPort),
        (nameof(McpDisabledTools), (a, b) => a.McpDisabledTools.SequenceEqual(b.McpDisabledTools, StringComparer.Ordinal)),
        (nameof(StartMinimized), (a, b) => a.StartMinimized == b.StartMinimized),
        (nameof(MinimizeToTray), (a, b) => a.MinimizeToTray == b.MinimizeToTray),
        (nameof(Autosave), (a, b) => a.Autosave == b.Autosave),
        (nameof(SpellCheck), (a, b) => a.SpellCheck == b.SpellCheck),
        (nameof(Window), (a, b) => a.Window == b.Window),
        (nameof(LastSelectedPath), (a, b) => string.Equals(a.LastSelectedPath, b.LastSelectedPath, StringComparison.Ordinal)),
        (nameof(CollapsedPaths), (a, b) => a.CollapsedPaths.SequenceEqual(b.CollapsedPaths, StringComparer.Ordinal)),
        (nameof(ExpandedPaths), (a, b) => a.ExpandedPaths.SequenceEqual(b.ExpandedPaths, StringComparer.Ordinal)),
        (nameof(IssueView), (a, b) => a.IssueView == b.IssueView),
        (nameof(KanbanHiddenColumns), (a, b) => a.KanbanHiddenColumns.SequenceEqual(b.KanbanHiddenColumns)),
    ];

    /// <summary>Property names in declaration order; the same names appear in <see cref="SettingsChangedEventArgs.Properties"/>.</summary>
    public static IReadOnlyList<string> PropertyNames { get; } = Properties.Select(p => p.Name).ToArray();

    /// <summary>Shallow copy; <see cref="WindowPlacement"/> and the lists are treated as immutable so sharing them is safe.</summary>
    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    /// <summary>Overwrites every property with the values from <paramref name="source"/>.</summary>
    public void CopyFrom(AppSettings source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Theme = source.Theme;
        DataPath = source.DataPath;
        McpEnabled = source.McpEnabled;
        McpPort = source.McpPort;
        McpDisabledTools = source.McpDisabledTools;
        StartMinimized = source.StartMinimized;
        MinimizeToTray = source.MinimizeToTray;
        Autosave = source.Autosave;
        SpellCheck = source.SpellCheck;
        Window = source.Window;
        LastSelectedPath = source.LastSelectedPath;
        CollapsedPaths = source.CollapsedPaths;
        ExpandedPaths = source.ExpandedPaths;
        IssueView = source.IssueView;
        KanbanHiddenColumns = source.KanbanHiddenColumns;
    }

    /// <summary>Names of the properties whose values differ from <paramref name="other"/>. Data paths compare case-insensitively.</summary>
    public IReadOnlyList<string> ChangedPropertiesSince(AppSettings other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var changed = new List<string>();
        foreach (var (name, same) in Properties)
        {
            if (!same(this, other))
            {
                changed.Add(name);
            }
        }

        return changed;
    }
}
