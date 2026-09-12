using CommunityToolkit.Mvvm.ComponentModel;
using Organizer.Mcp.Tools;

namespace Organizer.App.ViewModels;

/// <summary>
/// The "Tools" tree on the settings page: every MCP tool of <see cref="McpToolCatalog"/> with a
/// switch, grouped by kind, plus one switch per action (read / create / update / delete) that
/// spans all groups. Reports the resulting disabled set through <see cref="Changed"/>.
/// </summary>
public sealed partial class McpToolsVm : ObservableObject
{
    private bool _syncing;

    public McpToolsVm()
    {
        Groups = McpToolCatalog.Groups.Select(g => new McpToolGroupVm(this, g)).ToArray();
        Actions = Enum.GetValues<McpToolAction>().Select(a => new McpActionVm(this, a)).ToArray();
        Refresh();
    }

    public IReadOnlyList<McpToolGroupVm> Groups { get; }

    /// <summary>Read / Create / Update / Delete, each over every tool of that action.</summary>
    public IReadOnlyList<McpActionVm> Actions { get; }

    public IEnumerable<McpToolVm> Tools => Groups.SelectMany(g => g.Tools);

    /// <summary>"38 of 41 tools exposed".</summary>
    [ObservableProperty]
    public partial string SummaryText { get; private set; } = "";

    /// <summary>The names of the tools that are switched off, sorted.</summary>
    public IReadOnlyList<string> DisabledNames => Tools.Where(t => !t.IsEnabled).Select(t => t.Name).Order(StringComparer.Ordinal).ToArray();

    /// <summary>Raised after the user changed a switch (not while <see cref="Load"/> runs).</summary>
    public event EventHandler? Changed;

    /// <summary>Shows the given disabled set without raising <see cref="Changed"/>.</summary>
    public void Load(IReadOnlyList<string> disabled)
    {
        var off = new HashSet<string>(disabled, StringComparer.Ordinal);
        _syncing = true;
        try
        {
            foreach (McpToolVm tool in Tools)
            {
                tool.IsEnabled = !off.Contains(tool.Name);
            }
        }
        finally
        {
            _syncing = false;
        }

        Refresh();
    }

    /// <summary>Switches every tool with <paramref name="predicate"/> on or off (a group or action switch).</summary>
    internal void SetAll(Func<McpToolVm, bool> predicate, bool enabled)
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        try
        {
            foreach (McpToolVm tool in Tools.Where(predicate))
            {
                tool.IsEnabled = enabled;
            }
        }
        finally
        {
            _syncing = false;
        }

        OnToolChanged();
    }

    internal void OnToolChanged()
    {
        if (_syncing)
        {
            return;
        }

        Refresh();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh()
    {
        foreach (McpToolGroupVm group in Groups)
        {
            group.Refresh();
        }

        foreach (McpActionVm action in Actions)
        {
            action.Refresh();
        }

        int total = Tools.Count();
        int on = Tools.Count(t => t.IsEnabled);
        SummaryText = on == total ? $"All {total} tools exposed" : on == 0 ? "No tools exposed" : $"{on} of {total} tools exposed";
    }

    /// <summary>Three-state value for a set of tools: true = all on, false = all off, null = mixed.</summary>
    internal static bool? StateOf(IEnumerable<McpToolVm> tools)
    {
        int total = 0;
        int on = 0;
        foreach (McpToolVm tool in tools)
        {
            total++;
            if (tool.IsEnabled)
            {
                on++;
            }
        }

        return on == total ? true : on == 0 ? false : null;
    }

    internal static string CountText(IEnumerable<McpToolVm> tools)
    {
        var list = tools.ToList();
        int on = list.Count(t => t.IsEnabled);
        return on == list.Count ? $"{list.Count} on" : on == 0 ? $"{list.Count} off" : $"{on} of {list.Count} on";
    }
}

/// <summary>One tool: a switch with the tool's title and name.</summary>
public sealed partial class McpToolVm : ObservableObject
{
    private readonly McpToolsVm _owner;

    public McpToolVm(McpToolsVm owner, McpToolEntry entry)
    {
        _owner = owner;
        Name = entry.Name;
        Title = entry.Title;
        Action = entry.Action;
    }

    public string Name { get; }

    public string Title { get; }

    public McpToolAction Action { get; }

    /// <summary>"read", "create", "update" or "delete", shown next to the name.</summary>
    public string ActionText => Action.ToString().ToLowerInvariant();

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = true;

    partial void OnIsEnabledChanged(bool value) => _owner.OnToolChanged();
}

/// <summary>A group of tools (projects, issues, ...): a three-state switch over its tools.</summary>
public sealed partial class McpToolGroupVm : ObservableObject
{
    private readonly McpToolsVm _owner;
    private bool _refreshing;

    public McpToolGroupVm(McpToolsVm owner, McpToolGroup group)
    {
        _owner = owner;
        Title = group.Title;
        Tools = group.Tools.Select(t => new McpToolVm(owner, t)).ToArray();
    }

    public string Title { get; }

    public IReadOnlyList<McpToolVm> Tools { get; }

    /// <summary>true = every tool on, false = every tool off, null = mixed. Setting it switches all of them.</summary>
    [ObservableProperty]
    public partial bool? IsEnabled { get; set; }

    [ObservableProperty]
    public partial string CountText { get; private set; } = "";

    internal void Refresh()
    {
        _refreshing = true;
        try
        {
            IsEnabled = McpToolsVm.StateOf(Tools);
            CountText = McpToolsVm.CountText(Tools);
        }
        finally
        {
            _refreshing = false;
        }
    }

    partial void OnIsEnabledChanged(bool? value)
    {
        if (!_refreshing && value is { } enabled)
        {
            _owner.SetAll(t => Tools.Contains(t), enabled);
        }
    }
}

/// <summary>One action (read / create / update / delete): a three-state switch over every tool of that action in every group.</summary>
public sealed partial class McpActionVm : ObservableObject
{
    private readonly McpToolsVm _owner;
    private bool _refreshing;

    public McpActionVm(McpToolsVm owner, McpToolAction action)
    {
        _owner = owner;
        Action = action;
        Title = action switch
        {
            McpToolAction.Read => "Read (list, get, search)",
            McpToolAction.Create => "Create",
            McpToolAction.Update => "Update (edit, rename, move)",
            _ => "Delete",
        };
    }

    public McpToolAction Action { get; }

    public string Title { get; }

    [ObservableProperty]
    public partial bool? IsEnabled { get; set; }

    [ObservableProperty]
    public partial string CountText { get; private set; } = "";

    internal void Refresh()
    {
        _refreshing = true;
        try
        {
            IsEnabled = McpToolsVm.StateOf(_owner.Tools.Where(t => t.Action == Action));
            CountText = McpToolsVm.CountText(_owner.Tools.Where(t => t.Action == Action));
        }
        finally
        {
            _refreshing = false;
        }
    }

    partial void OnIsEnabledChanged(bool? value)
    {
        if (!_refreshing && value is { } enabled)
        {
            _owner.SetAll(t => t.Action == Action, enabled);
        }
    }
}
