using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Organizer.App.Logging;
using Organizer.App.Services;
using Organizer.App.ViewModels;
using Organizer.Core.Settings;
using Organizer.Mcp.Hosting;

namespace Organizer.App;

/// <summary>
/// Application entry point. Owns the DI container, the startup sequence, the main window and the
/// tray icon; handles activations redirected from other launches and the orderly exit.
/// </summary>
public partial class App : Application
{
    private readonly ILogger<App> _logger;
    private readonly DispatcherQueue _dispatcher;
    private MainWindow? _window;
    private TrayController? _tray;
    private LaunchRequest? _pendingActivation;
    private bool _started;
    private bool _exiting;

    public App()
    {
        // The Markdown preview's WebView2 keeps its profile here instead of next to the executable.
        Environment.SetEnvironmentVariable(
            "WEBVIEW2_USER_DATA_FOLDER",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Organizer", "WebView2"));

        InitializeComponent();
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        Services = ConfigureServices();
        _logger = Services.GetRequiredService<ILogger<App>>();

        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            _logger.LogCritical(e.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating}); {Memory}", e.IsTerminating, CrashReporter.MemoryFigures());
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            _logger.LogError(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };

        // Another launch (second start, organizer:// link) was redirected to this process.
        SingleInstance.Activated += (_, request) => _dispatcher.TryEnqueue(() => _ = HandleActivationAsync(request));
    }

    /// <summary>Application-wide service provider.</summary>
    public IServiceProvider Services { get; }

    /// <summary>The running <see cref="App"/> instance.</summary>
    public static new App Current => (App)Application.Current;

    /// <summary>Folder of the log files, for the settings page.</summary>
    public static string LogDirectory => FileLoggerProvider.DefaultDirectory;

    /// <summary>True while the tray icon exists, so hiding the window leaves a way back.</summary>
    public bool IsTrayAvailable => _tray is { IsAvailable: true };

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        LaunchRequest request = SingleInstance.CurrentRequest;
        _logger.LogInformation("Organizer {Version} starting{Minimized}{Link}", MainViewModel.Version,
            request.Minimized ? " (minimized)" : "", request.Link is null ? "" : " with link " + request.Link);
        Services.GetRequiredService<CrashReporter>().Start();
        try
        {
            // 1. settings  2. window (theme, placement) + tray icon  3. data folder + repository + watcher  4. MCP server
            await Services.GetRequiredService<ISettingsService>().LoadAsync();
            _window = Services.GetRequiredService<MainWindow>();
            _window.Closed += (_, _) =>
            {
                _logger.LogInformation("Main window closed");
                _tray?.Dispose();
            };

            _tray = Services.GetRequiredService<TrayController>();
            _tray.OpenRequested += (_, _) => _ = ShowWindowAsync();
            _tray.NewItemRequested += (_, _) => _ = RunInWindowAsync(vm => vm.NewItemCommand.ExecuteAsync(null));
            _tray.SettingsRequested += (_, _) => _ = RunInWindowAsync(vm => vm.OpenSettingsCommand.ExecuteAsync(null));
            _tray.ExitRequested += (_, _) => _ = ExitAsync();
            _tray.Start();

            bool hidden = (Services.GetRequiredService<ISettingsService>().Current.StartMinimized || request.Minimized) && _tray.IsAvailable;
            if (!hidden)
            {
                await _window.ShowAsync();
            }

            await Services.GetRequiredService<MainViewModel>().InitializeAsync();
            _started = true;

            if (request.Link is not null)
            {
                await HandleActivationAsync(request);
            }

            if (_pendingActivation is { } pending)
            {
                _pendingActivation = null;
                await HandleActivationAsync(pending);
            }
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Startup failed");
            await ShowFatalAsync("Organizer could not start", ex);
            _tray?.Dispose();
            Exit();
        }
    }

    // ----- activation ---------------------------------------------------------------------------

    /// <summary>A redirected launch: shows the window and opens the link, if any. <c>--minimized</c> alone does nothing.</summary>
    private async Task HandleActivationAsync(LaunchRequest request)
    {
        if (!_started)
        {
            _pendingActivation = request; // handled once the workspace is open
            return;
        }

        _logger.LogInformation("Activation: {Request}", request);
        if (request.Link is not null)
        {
            await RunInWindowAsync(vm =>
            {
                vm.OpenLink(request.Link);
                return Task.CompletedTask;
            });
        }
        else if (!request.Minimized)
        {
            await ShowWindowAsync();
        }
    }

    /// <summary>Brings the main window to the front (from the tray, or for a redirected launch).</summary>
    public Task ShowWindowAsync() => _window?.ShowAsync() ?? Task.CompletedTask;

    /// <summary>Shows the window, then runs <paramref name="action"/> on the main view model (dialogs need the window on screen).</summary>
    private async Task RunInWindowAsync(Func<MainViewModel, Task> action)
    {
        if (_window is null || _exiting)
        {
            return;
        }

        try
        {
            await _window.ShowAsync();
            await action(Services.GetRequiredService<MainViewModel>());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tray action failed");
        }
    }

    // ----- exit ---------------------------------------------------------------------------------

    /// <summary>
    /// Ends the process: a dirty editor may save or veto (the window is shown for that), then the
    /// settings are flushed, the MCP server stopped, the workspace closed and the tray icon removed.
    /// </summary>
    public async Task ExitAsync()
    {
        if (_exiting || _window is null)
        {
            return;
        }

        _exiting = true;
        try
        {
            var navigation = Services.GetRequiredService<INavigationService>();
            if (navigation.HasUnsavedChanges)
            {
                await _window.ShowAsync();
            }

            if (!await navigation.ConfirmLeaveAsync())
            {
                _exiting = false;
                return;
            }

            _window.RememberPlacement();
            await Services.GetRequiredService<MainViewModel>().ShutdownAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Shutdown failed");
        }

        _logger.LogInformation("Exiting; {Memory}", CrashReporter.MemoryFigures());
        Services.GetRequiredService<CrashReporter>().MarkCleanExit();
        _tray?.Dispose();
        _window.CloseNow();
    }

    private async void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        // XAML may still fail fast after this (an exception inside a binding callback is stowed), so
        // everything worth knowing goes to the log now.
        _logger.LogCritical(e.Exception, "Unhandled exception: {Message}; {Memory}", e.Message, CrashReporter.MemoryFigures());
        e.Handled = true;
        await ShowFatalAsync("Something went wrong", e.Exception);
    }

    private async Task ShowFatalAsync(string title, Exception ex)
    {
        try
        {
            var dialogs = Services.GetRequiredService<DialogService>();
            if (dialogs.XamlRoot is null)
            {
                return;
            }

            await dialogs.ShowErrorAsync(title, $"{ex.Message}\n\nDetails were written to {LogDirectory}.");
        }
        catch (Exception dialogError)
        {
            _logger.LogError(dialogError, "Could not show the error dialog");
        }
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        services.AddLogging(builder =>
        {
#if DEBUG
            const LogLevel level = LogLevel.Debug;
            builder.AddDebug();
#else
            const LogLevel level = LogLevel.Information;
#endif
            builder.SetMinimumLevel(level);
            builder.AddProvider(new FileLoggerProvider(minimumLevel: level));
        });

        // UI plumbing (the App is constructed on the UI thread, so its dispatcher is the UI dispatcher).
        services.AddSingleton<IUiDispatcher>(new DispatcherQueueUiDispatcher(DispatcherQueue.GetForCurrentThread()));
        services.AddSingleton<CrashReporter>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<IDialogService>(sp => sp.GetRequiredService<DialogService>());
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        services.AddSingleton<ThemeService>();

        // Core
        services.AddSingleton<ISettingsService>(sp => new SettingsService(logger: sp.GetRequiredService<ILogger<SettingsService>>()));
        services.AddSingleton<IWorkspaceService, WorkspaceService>();

        // Windows / view models
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<SearchViewModel>();
        services.AddSingleton<MainWindow>();
        services.AddSingleton<TrayController>();

        // MCP: the server reads the open workspace; the controller starts/stops it as the settings say.
        services.AddSingleton<IRepositoryAccessor, WorkspaceRepositoryAccessor>();
        services.AddSingleton<IMcpToolPolicy, SettingsToolPolicy>();
        services.AddSingleton<IMcpServerHost>(sp => new McpServerHost(sp.GetRequiredService<IRepositoryAccessor>(), sp.GetRequiredService<ILoggerFactory>(), sp.GetRequiredService<IMcpToolPolicy>()));
        services.AddSingleton<McpController>();

        return services.BuildServiceProvider();
    }
}
