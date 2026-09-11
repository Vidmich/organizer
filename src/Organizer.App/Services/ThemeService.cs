using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Organizer.Core.Settings;
using Windows.UI;

namespace Organizer.App.Services;

/// <summary>
/// Applies <see cref="AppSettings.Theme"/> to the window root and keeps the caption buttons of
/// the custom title bar readable in both themes. Reacts to settings changes and, in
/// <see cref="AppTheme.System"/> mode, to the Windows theme.
/// </summary>
public sealed class ThemeService
{
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _dispatcher;
    private Window? _window;
    private FrameworkElement? _root;

    public ThemeService(ISettingsService settings, IUiDispatcher dispatcher)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>The theme currently requested from settings.</summary>
    public ElementTheme RequestedTheme => ToElementTheme(_settings.Current.Theme);

    /// <summary>Takes over <paramref name="window"/>: applies the theme now and on every change.</summary>
    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_window is not null)
        {
            throw new InvalidOperationException("Already attached to a window.");
        }

        _window = window;
        _root = window.Content as FrameworkElement ?? throw new InvalidOperationException("The window has no content yet.");
        _root.ActualThemeChanged += (_, _) => ApplyTitleBarColors();
        _settings.Changed += OnSettingsChanged;
        Apply();
    }

    public static ElementTheme ToElementTheme(AppTheme theme) => theme switch
    {
        AppTheme.Light => ElementTheme.Light,
        AppTheme.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.Contains(nameof(AppSettings.Theme)))
        {
            _dispatcher.Post(Apply);
        }
    }

    private void Apply()
    {
        if (_root is null)
        {
            return;
        }

        _root.RequestedTheme = RequestedTheme;
        ApplyTitleBarColors();
    }

    private void ApplyTitleBarColors()
    {
        if (_window is null || _root is null)
        {
            return;
        }

        AppWindowTitleBar titleBar = _window.AppWindow.TitleBar;
        bool dark = _root.ActualTheme == ElementTheme.Dark;
        Color foreground = dark ? Colors.White : Colors.Black;
        Color inactive = dark ? Color.FromArgb(0xFF, 0x9A, 0x9A, 0x9A) : Color.FromArgb(0xFF, 0x7A, 0x7A, 0x7A);
        Color hover = dark ? Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0x00, 0x00, 0x00);
        Color pressed = dark ? Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x08, 0x00, 0x00, 0x00);

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = inactive;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = hover;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = pressed;
    }
}
