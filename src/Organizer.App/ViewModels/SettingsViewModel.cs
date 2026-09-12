using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.Core.Settings;
using Organizer.Core.Storage;
using Organizer.Mcp.Hosting;

namespace Organizer.App.ViewModels;

/// <summary>
/// The settings page: every control is bound to a property here, and each change is saved through
/// <see cref="ISettingsService"/> right away (a toggle, a theme choice, the port's Apply button).
/// The values follow <see cref="ISettingsService.Changed"/>, so a setting changed elsewhere (the
/// editor's Autosave menu, a restored settings file) is reflected while the page is open.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly IWorkspaceService _workspace;
    private readonly McpController _mcp;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly MainViewModel _owner;
    private readonly ILogger<SettingsViewModel> _logger;
    private IOrganizerRepository? _repository;
    private bool _syncing;
    private bool _disposed;

    public SettingsViewModel(
        ISettingsService settings,
        IWorkspaceService workspace,
        McpController mcp,
        IDialogService dialogs,
        IUiDispatcher dispatcher,
        MainViewModel owner,
        ILogger<SettingsViewModel> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _mcp = mcp ?? throw new ArgumentNullException(nameof(mcp));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        McpTools = new McpToolsVm();
        LoadFromSettings();
        LoadStartupRegistration();
        AttachRepository();
        UpdateMcpStatus(_mcp.Status);
        McpTools.Changed += OnMcpToolsChanged;

        _settings.Changed += OnSettingsChanged;
        _workspace.Changed += OnWorkspaceChanged;
        _mcp.StatusChanged += OnMcpStatusChanged;
    }

    // ----- appearance ---------------------------------------------------------------------------

    /// <summary>Index into System / Light / Dark (the <see cref="AppTheme"/> order).</summary>
    [ObservableProperty]
    public partial int ThemeIndex { get; set; }

    partial void OnThemeIndexChanged(int value)
    {
        if (value >= 0 && Enum.IsDefined((AppTheme)value))
        {
            Persist("Theme", s => s.Theme = (AppTheme)value);
        }
    }

    // ----- data ---------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string DataPath { get; set; } = "";

    /// <summary>"3 projects · 7 lists · 42 items" for the open folder.</summary>
    [ObservableProperty]
    public partial string DataSummary { get; set; } = "";

    [RelayCommand]
    private Task BrowseDataFolder() => RunAsync("Change data folder", async () =>
    {
        string? picked = await _dialogs.PickFolderAsync(DataPath);
        if (picked is null)
        {
            return;
        }

        if (!SettingsValidator.TryNormalizeDataPath(picked, out string folder, out string? error))
        {
            await _dialogs.ShowErrorAsync("This folder cannot be used", error!);
            return;
        }

        if (PathGuard.PathComparer.Equals(folder, _settings.Current.DataPath))
        {
            _owner.ShowMessage(InfoBarSeverity.Informational, "Nothing changed", "That is already the data folder.");
            return;
        }

        string message = $"Organizer will use\n{folder}\n\nExisting data stays where it is; "
            + (HasOrganizerData(folder) ? "the projects found in the new folder are shown." : "the new folder starts with a 'No project' holding an empty Notes list.");
        if (!await _dialogs.ConfirmAsync("Switch to this folder?", message, "Switch"))
        {
            return;
        }

        await _settings.UpdateAsync(s => s.DataPath = folder); // the main view model reopens the workspace
        DataPath = _settings.Current.DataPath;
    });

    [RelayCommand]
    private void OpenDataFolder() => Run("Open data folder", () =>
    {
        if (Directory.Exists(DataPath))
        {
            ShellLauncher.OpenFolder(DataPath);
        }
        else
        {
            _owner.ShowMessage(InfoBarSeverity.Warning, "Folder not found", DataPath);
        }
    });

    private static bool HasOrganizerData(string folder)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateDirectories(folder).Any(d => !Path.GetFileName(d).StartsWith('.'));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ----- MCP server ---------------------------------------------------------------------------

    [ObservableProperty]
    public partial bool McpEnabled { get; set; }

    partial void OnMcpEnabledChanged(bool value) => Persist("MCP server", s => s.McpEnabled = value);

    /// <summary>The tree of tools the server exposes (Settings ▸ MCP server ▸ Tools); every change is saved right away.</summary>
    public McpToolsVm McpTools { get; }

    private void OnMcpToolsChanged(object? sender, EventArgs e)
    {
        IReadOnlyList<string> disabled = McpTools.DisabledNames;
        Persist("MCP tools", s => s.McpDisabledTools = disabled);
    }

    /// <summary>The port as typed; <see cref="ApplyPortCommand"/> saves it. Double because <c>NumberBox</c> binds a double (NaN when empty).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PortError), nameof(HasPortError))]
    [NotifyCanExecuteChangedFor(nameof(ApplyPortCommand))]
    public partial double PortValue { get; set; }

    /// <summary>Inline validation message for <see cref="PortValue"/>, or null.</summary>
    public string? PortError
    {
        get
        {
            if (double.IsNaN(PortValue) || PortValue != Math.Floor(PortValue))
            {
                return "Enter a whole number.";
            }

            return PortValue is < int.MinValue or > int.MaxValue
                ? SettingsValidator.ValidatePort(int.MaxValue)
                : SettingsValidator.ValidatePort((int)PortValue);
        }
    }

    public bool HasPortError => PortError is not null;

    private bool CanApplyPort => PortError is null && (int)PortValue != _settings.Current.McpPort;

    [RelayCommand(CanExecute = nameof(CanApplyPort))]
    private Task ApplyPort()
    {
        int port = (int)PortValue;
        return PersistAsync("MCP port", s => s.McpPort = port);
    }

    [ObservableProperty]
    public partial string McpStatusText { get; set; } = "";

    [ObservableProperty]
    public partial InfoBarSeverity McpStatusSeverity { get; set; } = InfoBarSeverity.Informational;

    /// <summary>Endpoint for the configured port, shown next to the copy button.</summary>
    [ObservableProperty]
    public partial string McpUrl { get; set; } = "";

    [RelayCommand]
    private void CopyClientConfig() => Run("Copy client config", () =>
    {
        ShellLauncher.CopyText(McpEndpoint.ClientConfigJson(_settings.Current.McpPort));
        _owner.ShowMessage(InfoBarSeverity.Success, "Client configuration copied", "Paste it into the mcpServers section of your MCP client's settings.");
    });

    private void OnMcpStatusChanged(object? sender, McpServerStatus status) => _dispatcher.Post(() => UpdateMcpStatus(status));

    private void UpdateMcpStatus(McpServerStatus status)
    {
        int port = _settings.Current.McpPort;
        McpUrl = McpEndpoint.UrlFor(port);
        (McpStatusText, McpStatusSeverity) = status.State switch
        {
            McpServerState.Running => ($"Listening on {status.Url}", InfoBarSeverity.Success),
            McpServerState.Starting => ($"Starting on port {status.Port}…", InfoBarSeverity.Informational),
            McpServerState.Error => ($"Error: {status.Error ?? "the server could not start."}", InfoBarSeverity.Error),
            _ => (_settings.Current.McpEnabled ? "Stopped" : "Stopped (disabled)", InfoBarSeverity.Informational),
        };
    }

    // ----- startup & tray -----------------------------------------------------------------------

    [ObservableProperty]
    public partial bool StartMinimized { get; set; }

    partial void OnStartMinimizedChanged(bool value) => Persist("Start minimized", s => s.StartMinimized = value);

    [ObservableProperty]
    public partial bool MinimizeToTray { get; set; }

    partial void OnMinimizeToTrayChanged(bool value) => Persist("Minimize to tray", s => s.MinimizeToTray = value);

    /// <summary>Mirrors the <c>Run</c> registry entry (see <see cref="StartupRegistration"/>), not a setting in the file.</summary>
    [ObservableProperty]
    public partial bool RunAtStartup { get; set; }

    [ObservableProperty]
    public partial bool CanChangeRunAtStartup { get; set; } = true;

    partial void OnRunAtStartupChanged(bool value)
    {
        if (_syncing)
        {
            return;
        }

        try
        {
            StartupRegistration.SetEnabled(value);
            _logger.LogInformation("Run at startup {State}", value ? "enabled" : "disabled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Run at startup could not be changed");
            _owner.ShowMessage(InfoBarSeverity.Error, "Run at startup could not be changed", ex.Message);
            Sync(() => RunAtStartup = !value);
        }
    }

    private void LoadStartupRegistration()
    {
        try
        {
            Sync(() => RunAtStartup = StartupRegistration.IsEnabled());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The startup registration could not be read");
            CanChangeRunAtStartup = false;
        }
    }

    // ----- editor -------------------------------------------------------------------------------

    [ObservableProperty]
    public partial bool Autosave { get; set; }

    partial void OnAutosaveChanged(bool value) => Persist("Autosave", s => s.Autosave = value);

    [ObservableProperty]
    public partial bool SpellCheck { get; set; }

    partial void OnSpellCheckChanged(bool value) => Persist("SpellCheck", s => s.SpellCheck = value);

    // ----- about --------------------------------------------------------------------------------

    public string Version => MainViewModel.Version;

    public string LogsFolder => App.LogDirectory;

    public string SettingsFile => _settings.FilePath;

    /// <summary>The data folder layout document shipped next to the executable.</summary>
    public static string DataLayoutDocument => Path.Combine(AppContext.BaseDirectory, "docs", "data-folder.md");

    [RelayCommand]
    private void OpenLogsFolder() => Run("Open logs folder", () =>
    {
        Directory.CreateDirectory(LogsFolder);
        ShellLauncher.OpenFolder(LogsFolder);
    });

    [RelayCommand]
    private void ShowSettingsFile() => Run("Show settings file", () =>
    {
        if (File.Exists(SettingsFile))
        {
            ShellLauncher.RevealInExplorer(SettingsFile);
        }
        else
        {
            ShellLauncher.OpenFolder(Path.GetDirectoryName(SettingsFile)!);
        }
    });

    [RelayCommand]
    private void OpenDataLayoutDocument() => Run("Open document", () =>
    {
        if (!File.Exists(DataLayoutDocument))
        {
            _owner.ShowMessage(InfoBarSeverity.Warning, "Document not found", DataLayoutDocument);
            return;
        }

        ShellLauncher.OpenTextFile(DataLayoutDocument);
    });

    // ----- persistence --------------------------------------------------------------------------

    /// <summary>Copies the live settings into the bound properties without triggering saves.</summary>
    private void LoadFromSettings() => Sync(() =>
    {
        AppSettings s = _settings.Current;
        ThemeIndex = (int)s.Theme;
        DataPath = _workspace.DataPath ?? s.DataPath;
        McpEnabled = s.McpEnabled;
        PortValue = s.McpPort;
        McpTools.Load(s.McpDisabledTools);
        StartMinimized = s.StartMinimized;
        MinimizeToTray = s.MinimizeToTray;
        Autosave = s.Autosave;
        SpellCheck = s.SpellCheck;
        ApplyPortCommand.NotifyCanExecuteChanged();
    });

    private void Sync(Action apply)
    {
        bool was = _syncing;
        _syncing = true;
        try
        {
            apply();
        }
        finally
        {
            _syncing = was;
        }
    }

    /// <summary>Fire-and-forget save from a property setter (toggles, radio buttons).</summary>
    private void Persist(string what, Action<AppSettings> apply)
    {
        if (!_syncing)
        {
            _ = PersistAsync(what, apply);
        }
    }

    private async Task PersistAsync(string what, Action<AppSettings> apply)
    {
        try
        {
            await _settings.UpdateAsync(apply);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving {What} failed", what);
            _owner.ShowMessage(InfoBarSeverity.Error, $"{what} could not be saved", ex.Message);
            LoadFromSettings(); // back to what is actually in effect
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e) => _dispatcher.Post(() =>
    {
        if (_disposed)
        {
            return;
        }

        LoadFromSettings();
        if (e.Contains(nameof(AppSettings.McpPort)) || e.Contains(nameof(AppSettings.McpEnabled)))
        {
            UpdateMcpStatus(_mcp.Status);
        }
    });

    // ----- data folder contents -----------------------------------------------------------------

    private void OnWorkspaceChanged(object? sender, EventArgs e) => _dispatcher.Post(() =>
    {
        if (!_disposed)
        {
            AttachRepository();
            DataPath = _workspace.DataPath ?? _settings.Current.DataPath;
        }
    });

    private void OnRepositoryChanged(object? sender, RepositoryChangedEventArgs e) => _dispatcher.Post(UpdateSummary);

    private void AttachRepository()
    {
        if (_repository is not null)
        {
            _repository.Changed -= OnRepositoryChanged;
        }

        _repository = _workspace.Repository;
        if (_repository is not null)
        {
            _repository.Changed += OnRepositoryChanged;
        }

        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_disposed)
        {
            return;
        }

        if (_repository is null)
        {
            DataSummary = "The folder is not open (see the message on the start page).";
            return;
        }

        int projects = _repository.Projects.Count;
        int lists = _repository.Projects.Sum(p => p.Lists.Count);
        int items = _repository.Projects.Sum(p => p.Lists.Sum(l => l.Items.Count));
        DataSummary = $"{Plural(projects, "project")} · {Plural(lists, "list")} · {Plural(items, "item")}";
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    // ----- helpers ------------------------------------------------------------------------------

    private async Task RunAsync(string action, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed", action);
            _owner.ShowMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
        }
    }

    private void Run(string action, Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed", action);
            _owner.ShowMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        McpTools.Changed -= OnMcpToolsChanged;
        _workspace.Changed -= OnWorkspaceChanged;
        _mcp.StatusChanged -= OnMcpStatusChanged;
        if (_repository is not null)
        {
            _repository.Changed -= OnRepositoryChanged;
        }
    }
}
