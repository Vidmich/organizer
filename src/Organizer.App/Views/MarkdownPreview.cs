using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Organizer.App.Views;

/// <summary>
/// Rendered Markdown preview on a <see cref="WebView2"/>. One browser instance is shared by all
/// previews (a page is created per navigation, a WebView2 is expensive) and re-parented into the
/// preview that is currently loaded. The page shell (CSS, message handling) is loaded once; every
/// <see cref="Html"/> change is pushed as a message, so the browser keeps its scroll position while
/// the user types. Relative links and images resolve against <see cref="BaseFolder"/> through a
/// virtual host; every link click is reported through <see cref="LinkActivated"/> instead of navigating.
/// </summary>
public sealed partial class MarkdownPreview : UserControl
{
    /// <summary>Host name the base folder is mapped to inside the browser.</summary>
    public const string VirtualHost = "preview.organizer";

    private static readonly string Shell = BuildShell();
    private static WebView2? _web;
    private static MarkdownPreview? _host;
    private static bool _initializing;
    private static bool _ready;
    private static string? _mappedFolder;
    private static string? _pushedHtml;
    private static string? _pushedTheme;

    private readonly ILogger<MarkdownPreview> _logger;

    public static readonly DependencyProperty HtmlProperty =
        DependencyProperty.Register(nameof(Html), typeof(string), typeof(MarkdownPreview), new PropertyMetadata("", (d, _) => ((MarkdownPreview)d).PushHtml()));

    public static readonly DependencyProperty BaseFolderProperty =
        DependencyProperty.Register(nameof(BaseFolder), typeof(string), typeof(MarkdownPreview), new PropertyMetadata("", (d, _) => ((MarkdownPreview)d).MapFolder()));

    public MarkdownPreview()
    {
        _logger = App.Current.Services.GetService(typeof(ILogger<MarkdownPreview>)) as ILogger<MarkdownPreview>
            ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<MarkdownPreview>.Instance;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        ActualThemeChanged += (_, _) => PushTheme();
    }

    /// <summary>HTML fragment produced by <c>MarkdownHtml.Render</c>.</summary>
    public string Html
    {
        get => (string)GetValue(HtmlProperty);
        set => SetValue(HtmlProperty, value);
    }

    /// <summary>Folder that relative URLs in the preview refer to (the item's list folder).</summary>
    public string BaseFolder
    {
        get => (string)GetValue(BaseFolderProperty);
        set => SetValue(BaseFolderProperty, value);
    }

    /// <summary>A link in the preview was clicked. The argument is the href as written (relative or absolute).</summary>
    public event EventHandler<string>? LinkActivated;

    private bool IsHost => ReferenceEquals(_host, this);

    // ----- shared browser -----------------------------------------------------------------------

    private void Attach()
    {
        if (_host is { } previous && !ReferenceEquals(previous, this))
        {
            previous.Content = null;
        }

        _host = this;
        if (_web is null)
        {
            _web = new WebView2 { DefaultBackgroundColor = Colors.Transparent, IsTabStop = false };
            Content = _web;
            _ = InitializeAsync(_web);
            return;
        }

        Content = _web;
        _pushedHtml = null;
        MapFolder();
        PushTheme();
        PushHtml();
        if (_ready && _web.CoreWebView2 is { } core)
        {
            core.PostWebMessageAsString("scroll:top"); // a new item starts at the top
        }
    }

    private void Detach()
    {
        if (IsHost)
        {
            _host = null;
        }

        Content = null; // the browser stays alive for the next preview
    }

    private async Task InitializeAsync(WebView2 web)
    {
        if (_initializing)
        {
            return;
        }

        _initializing = true;
        try
        {
            await web.EnsureCoreWebView2Async();
            CoreWebView2 core = web.CoreWebView2;
            CoreWebView2Settings settings = core.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsWebMessageEnabled = true;

            core.WebMessageReceived += OnWebMessage;
            core.NavigationStarting += OnNavigationStarting;
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                _host?.LinkActivated?.Invoke(_host, e.Uri);
            };

            _host?.MapFolder();
            core.NavigateToString(Shell);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "WebView2 could not be created; the Markdown preview is unavailable");
            _web = null;
            Content = new TextBlock
            {
                Text = "The preview needs the Microsoft Edge WebView2 Runtime.\n" + ex.Message,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(16),
            };
        }
        finally
        {
            _initializing = false;
        }
    }

    private static void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs e)
    {
        // The shell is the only document ever shown; clicks are intercepted in script and reported.
        if (!e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            _host?.LinkActivated?.Invoke(_host, e.Uri);
        }
    }

    private static void OnWebMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string message;
        try
        {
            message = e.TryGetWebMessageAsString();
        }
        catch (Exception)
        {
            return; // not a string message; nothing of ours
        }

        if (message == "ready")
        {
            _ready = true;
            _pushedHtml = null;
            _pushedTheme = null;
            _host?.PushTheme();
            _host?.PushHtml();
        }
        else if (message.StartsWith("link:", StringComparison.Ordinal) && _host is { } host)
        {
            host.LinkActivated?.Invoke(host, message["link:".Length..]);
        }
    }

    private void MapFolder()
    {
        if (!IsHost || _web?.CoreWebView2 is not { } core)
        {
            return;
        }

        string folder = BaseFolder;
        if (folder == _mappedFolder)
        {
            return;
        }

        if (_mappedFolder is not null)
        {
            core.ClearVirtualHostNameToFolderMapping(VirtualHost);
        }

        _mappedFolder = folder;
        if (folder.Length > 0 && Directory.Exists(folder))
        {
            core.SetVirtualHostNameToFolderMapping(VirtualHost, folder, CoreWebView2HostResourceAccessKind.Allow);
        }
    }

    private void PushHtml()
    {
        if (IsHost && _ready && _web?.CoreWebView2 is { } core && Html != _pushedHtml)
        {
            _pushedHtml = Html;
            core.PostWebMessageAsString("html:" + Html);
        }
    }

    private void PushTheme()
    {
        if (IsHost && _ready && _web?.CoreWebView2 is { } core)
        {
            string theme = ActualTheme == ElementTheme.Dark ? "dark" : "light";
            if (theme != _pushedTheme)
            {
                _pushedTheme = theme;
                core.PostWebMessageAsString("theme:" + theme);
            }
        }
    }

    private static string BuildShell() => $$"""
        <!DOCTYPE html>
        <html>
        <head>
        <meta charset="utf-8">
        <base href="https://{{VirtualHost}}/">
        <style>
        :root {
          --fg: #1b1b1b; --fg2: #5c5c5c; --link: #005fb8; --border: #e0e0e0; --code-bg: #ebebeb;
          --quote: #8a8a8a; --table-alt: #f7f7f7; --mark: #fff3a3;
        }
        html[data-theme="dark"] {
          color-scheme: dark;
          --fg: #f0f0f0; --fg2: #a6a6a6; --link: #4cc2ff; --border: #3a3a3a; --code-bg: #333333;
          --quote: #8a8a8a; --table-alt: #262626; --mark: #6b5d1a;
        }
        html, body { background: transparent; margin: 0; }
        body {
          color: var(--fg); font: 14px/1.6 "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif;
          padding: 4px 16px 24px 16px; word-wrap: break-word; overflow-wrap: break-word;
        }
        #content > :first-child { margin-top: 8px; }
        h1, h2, h3, h4, h5, h6 { font-family: "Segoe UI Variable Display", "Segoe UI", system-ui, sans-serif; font-weight: 600; line-height: 1.3; margin: 1.4em 0 0.5em; }
        h1 { font-size: 1.7em; } h2 { font-size: 1.4em; } h3 { font-size: 1.2em; } h4 { font-size: 1.05em; }
        h1, h2 { padding-bottom: 0.25em; border-bottom: 1px solid var(--border); }
        p, ul, ol, pre, table, blockquote { margin: 0 0 0.9em; }
        a { color: var(--link); text-decoration: none; } a:hover { text-decoration: underline; }
        code, pre { font-family: "Cascadia Mono", "Cascadia Code", Consolas, monospace; font-size: 0.92em; }
        code { background: var(--code-bg); padding: 0.1em 0.35em; border-radius: 4px; }
        pre { background: var(--code-bg); padding: 10px 12px; border-radius: 6px; overflow-x: auto; }
        pre code { background: none; padding: 0; }
        blockquote { border-left: 3px solid var(--border); margin-left: 0; padding: 0.1em 1em; color: var(--quote); }
        ul, ol { padding-left: 1.6em; }
        li + li { margin-top: 0.15em; }
        li.task-list-item { list-style: none; margin-left: -1.4em; }
        input[type=checkbox] { margin: 0 0.5em 0 0; vertical-align: -1px; }
        hr { border: 0; border-top: 1px solid var(--border); margin: 1.4em 0; }
        table { border-collapse: collapse; max-width: 100%; }
        th, td { border: 1px solid var(--border); padding: 5px 10px; text-align: left; vertical-align: top; }
        th { font-weight: 600; } tbody tr:nth-child(even) { background: var(--table-alt); }
        img { max-width: 100%; height: auto; }
        mark { background: var(--mark); color: inherit; }
        del { color: var(--fg2); }
        .footnotes { font-size: 0.9em; color: var(--fg2); }
        .empty { color: var(--fg2); font-style: italic; }
        </style>
        </head>
        <body>
        <div id="content"></div>
        <script>
        (function () {
          const content = document.getElementById('content');
          const host = window.chrome && window.chrome.webview;
          if (!host) { return; }
          host.addEventListener('message', function (e) {
            const m = String(e.data);
            if (m.startsWith('html:')) {
              const html = m.substring(5);
              content.innerHTML = html.length ? html : '<p class="empty">Nothing to preview yet.</p>';
            } else if (m.startsWith('theme:')) {
              document.documentElement.dataset.theme = m.substring(6);
            } else if (m === 'scroll:top') {
              window.scrollTo(0, 0);
            }
          });
          document.addEventListener('click', function (e) {
            const a = e.target.closest('a[href]');
            if (!a) { return; }
            const href = a.getAttribute('href') || '';
            if (href.startsWith('#')) { return; }
            e.preventDefault();
            host.postMessage('link:' + href);
          });
          host.postMessage('ready');
        })();
        </script>
        </body>
        </html>
        """;
}
