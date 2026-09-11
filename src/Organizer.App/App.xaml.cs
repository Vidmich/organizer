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

/// <summary>Application entry point. Owns the DI container, the startup sequence and the main window.</summary>
public partial class App : Application
{
    private readonly ILogger<App> _logger;
    private MainWindow? _window;

    public App()
    {
        // The Markdown preview's WebView2 keeps its profile here instead of next to the executable.
        Environment.SetEnvironmentVariable(
            "WEBVIEW2_USER_DATA_FOLDER",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Organizer", "WebView2"));

        InitializeComponent();
        Services = ConfigureServices();
        _logger = Services.GetRequiredService<ILogger<App>>();

        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            _logger.LogCritical(e.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            _logger.LogError(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };
    }

    /// <summary>Application-wide service provider.</summary>
    public IServiceProvider Services { get; }

    /// <summary>The running <see cref="App"/> instance.</summary>
    public static new App Current => (App)Application.Current;

    /// <summary>Folder of the log files, for the settings page.</summary>
    public static string LogDirectory => FileLoggerProvider.DefaultDirectory;

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _logger.LogInformation("Organizer {Version} starting", MainViewModel.Version);
        try
        {
            // 1. settings  2. window (theme, placement)  3. data folder + repository + watcher  4. MCP server
            await Services.GetRequiredService<ISettingsService>().LoadAsync();
            _window = Services.GetRequiredService<MainWindow>();
            _window.Closed += (_, _) => _logger.LogInformation("Main window closed");
            _window.Activate();
            await Services.GetRequiredService<MainViewModel>().InitializeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Startup failed");
            await ShowFatalAsync("Organizer could not start", ex);
            Exit();
        }
    }

    private async void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        _logger.LogError(e.Exception, "Unhandled exception: {Message}", e.Message);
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

        // MCP: the server reads the open workspace; the controller starts/stops it as the settings say.
        services.AddSingleton<IRepositoryAccessor, WorkspaceRepositoryAccessor>();
        services.AddSingleton<IMcpServerHost>(sp => new McpServerHost(sp.GetRequiredService<IRepositoryAccessor>(), sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<McpController>();

        return services.BuildServiceProvider();
    }
}
