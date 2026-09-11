using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace Organizer.App;

/// <summary>Application entry point. Owns the DI container and the main window.</summary>
public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        Services = ConfigureServices();
    }

    /// <summary>Application-wide service provider.</summary>
    public IServiceProvider Services { get; }

    /// <summary>The running <see cref="App"/> instance.</summary>
    public static new App Current => (App)Application.Current;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = Services.GetRequiredService<MainWindow>();
        _window.Activate();
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
#if DEBUG
            builder.AddDebug();
#endif
        });

        // Windows / view models
        services.AddSingleton<MainWindow>();

        // Core, MCP and view-model registrations are added by later tasks.

        return services.BuildServiceProvider();
    }
}
