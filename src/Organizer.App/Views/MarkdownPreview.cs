using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Organizer.App.ViewModels;

namespace Organizer.App.Views;

/// <summary>An edit made in the hybrid editor: the whole body, and whether the edited block was just left.</summary>
public sealed record HybridEdit(string Text, bool Commit);

/// <summary>
/// Rendered Markdown preview on a <see cref="WebView2"/>. One browser instance is shared by all
/// previews (a page is created per navigation, a WebView2 is expensive) and re-parented into the
/// preview that is currently loaded. The page shell (CSS, script) is loaded once; every
/// <see cref="Document"/> change is pushed as a message, so the browser keeps its scroll position while
/// the user types. Relative links and images resolve against <see cref="BaseFolder"/> through a
/// virtual host; every link click is reported through <see cref="LinkActivated"/> instead of navigating.
/// <para>
/// With <see cref="IsHybrid"/> the preview doubles as the editor: clicking a block swaps it for a
/// text area holding its raw Markdown lines (the blocks carry their line numbers, see
/// <c>MarkdownHtml</c>); every keystroke comes back through <see cref="SourceEdited"/> as the whole
/// body, and leaving the block renders it again. The page echoes a per-preview token with its edits
/// so a late message from a page that was navigated away from cannot land in the next item.
/// </para>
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
    private static PreviewDocument? _pushedDocument;
    private static ModeMessage? _pushedMode;
    private static string? _pushedTheme;
    private static int _nextToken;

    private readonly ILogger<MarkdownPreview> _logger;
    private readonly int _token = ++_nextToken;

    public static readonly DependencyProperty DocumentProperty =
        DependencyProperty.Register(nameof(Document), typeof(PreviewDocument), typeof(MarkdownPreview), new PropertyMetadata(PreviewDocument.Empty, (d, _) => ((MarkdownPreview)d).PushDocument()));

    public static readonly DependencyProperty BaseFolderProperty =
        DependencyProperty.Register(nameof(BaseFolder), typeof(string), typeof(MarkdownPreview), new PropertyMetadata("", (d, _) => ((MarkdownPreview)d).MapFolder()));

    public static readonly DependencyProperty IsHybridProperty =
        DependencyProperty.Register(nameof(IsHybrid), typeof(bool), typeof(MarkdownPreview), new PropertyMetadata(false, (d, _) => ((MarkdownPreview)d).PushMode()));

    public static readonly DependencyProperty IsEditableProperty =
        DependencyProperty.Register(nameof(IsEditable), typeof(bool), typeof(MarkdownPreview), new PropertyMetadata(true, (d, _) => ((MarkdownPreview)d).PushMode()));

    public static readonly DependencyProperty SpellCheckProperty =
        DependencyProperty.Register(nameof(SpellCheck), typeof(bool), typeof(MarkdownPreview), new PropertyMetadata(false, (d, _) => ((MarkdownPreview)d).PushMode()));

    public MarkdownPreview()
    {
        _logger = App.Current.Services.GetService(typeof(ILogger<MarkdownPreview>)) as ILogger<MarkdownPreview>
            ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<MarkdownPreview>.Instance;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        ActualThemeChanged += (_, _) => PushTheme();
    }

    /// <summary>The rendered body and its source.</summary>
    public PreviewDocument Document
    {
        get => (PreviewDocument)GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    /// <summary>Folder that relative URLs in the preview refer to (the item's list folder).</summary>
    public string BaseFolder
    {
        get => (string)GetValue(BaseFolderProperty);
        set => SetValue(BaseFolderProperty, value);
    }

    /// <summary>Blocks turn into their raw Markdown when clicked.</summary>
    public bool IsHybrid
    {
        get => (bool)GetValue(IsHybridProperty);
        set => SetValue(IsHybridProperty, value);
    }

    /// <summary>False keeps a hybrid preview read-only (a deleted item).</summary>
    public bool IsEditable
    {
        get => (bool)GetValue(IsEditableProperty);
        set => SetValue(IsEditableProperty, value);
    }

    /// <summary>Spell-checks the text areas of the hybrid editor.</summary>
    public bool SpellCheck
    {
        get => (bool)GetValue(SpellCheckProperty);
        set => SetValue(SpellCheckProperty, value);
    }

    /// <summary>A link in the preview was clicked. The argument is the href as written (relative or absolute).</summary>
    public event EventHandler<string>? LinkActivated;

    /// <summary>The hybrid editor changed the body.</summary>
    public event EventHandler<HybridEdit>? SourceEdited;

    /// <summary>Ctrl+S was pressed inside the preview (the page's accelerators do not see keys the browser has).</summary>
    public event EventHandler? SaveRequested;

    private bool IsHost => ReferenceEquals(_host, this);

    /// <summary>Puts the caret into the first block of the hybrid editor.</summary>
    public void FocusEditor()
    {
        if (IsHost && _web is not null)
        {
            _web.IsTabStop = true; // Focus() fails on a control that is not a tab stop
            _web.Focus(FocusState.Programmatic);
            Post("focus");
        }
    }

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
        _pushedDocument = null;
        _pushedMode = null;
        MapFolder();
        PushTheme();
        PushMode();
        PushDocument();
        Post("scroll:top"); // a new item starts at the top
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
            settings.AreDefaultContextMenusEnabled = true; // trimmed in OnContextMenuRequested; disabling them would also drop the spell checker's menu (and blur the hybrid editor on right-click)
            settings.AreDevToolsEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsWebMessageEnabled = true;

            core.WebMessageReceived += OnWebMessage;
            core.NavigationStarting += OnNavigationStarting;
            core.ContextMenuRequested += OnContextMenuRequested;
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

    /// <summary>
    /// Keeps the browser's context menu down to what a text box offers: the spell checker's suggestions and the
    /// clipboard while a block of the hybrid editor is being edited, Copy over a selection of the preview, nothing
    /// otherwise. Back, Refresh, Save as, Print, Emoji, More tools and the like are not this app's.
    /// </summary>
    private static void OnContextMenuRequested(CoreWebView2 sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        IList<CoreWebView2ContextMenuItem> items = e.MenuItems;
        CoreWebView2ContextMenuTarget target = e.ContextMenuTarget;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            CoreWebView2ContextMenuItem item = items[i];
            bool keep = item.Kind == CoreWebView2ContextMenuItemKind.Separator || item.Name switch
            {
                "spellcheck" or "spellCheck" => true,
                "cut" or "paste" or "pasteAndMatchStyle" or "selectAll" or "undo" or "redo" => target.IsEditable,
                "copy" => target.IsEditable || target.HasSelection,
                _ => false,
            };
            if (!keep)
            {
                items.RemoveAt(i);
            }
        }

        // No separator at either end and none next to another
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Kind == CoreWebView2ContextMenuItemKind.Separator
                && (i == 0 || i == items.Count - 1 || items[i - 1].Kind == CoreWebView2ContextMenuItemKind.Separator))
            {
                items.RemoveAt(i);
            }
        }

        if (items.Count == 0)
        {
            e.Handled = true; // nothing to show: no menu at all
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
            _pushedDocument = null;
            _pushedMode = null;
            _pushedTheme = null;
            _host?.PushTheme();
            _host?.PushMode();
            _host?.PushDocument();
        }
        else if (_host is not { } host)
        {
            return;
        }
        else if (message.StartsWith("link:", StringComparison.Ordinal))
        {
            host.LinkActivated?.Invoke(host, message["link:".Length..]);
        }
        else if (message.StartsWith("edit:", StringComparison.Ordinal))
        {
            EditMessage? edit = null;
            try
            {
                edit = JsonSerializer.Deserialize(message.AsSpan("edit:".Length), PreviewJsonContext.Default.EditMessage);
            }
            catch (JsonException ex)
            {
                host._logger.LogWarning(ex, "Malformed edit message from the preview");
            }

            if (edit is not null && edit.Token == host._token)
            {
                host.SourceEdited?.Invoke(host, new HybridEdit(edit.Text, edit.Commit));
            }
        }
        else if (message == "key:save")
        {
            host.SaveRequested?.Invoke(host, EventArgs.Empty);
        }
        else if (message.StartsWith("error:", StringComparison.Ordinal))
        {
            host._logger.LogWarning("Preview script error: {Error}", message["error:".Length..]);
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

    private void Post(string message)
    {
        if (IsHost && _ready && _web?.CoreWebView2 is { } core)
        {
            core.PostWebMessageAsString(message);
        }
    }

    private void PushDocument()
    {
        PreviewDocument document = Document ?? PreviewDocument.Empty;
        // Every render is pushed, even one that looks like the last: the page skips renders that
        // arrive while a block is being edited and needs the one that follows the commit.
        if (IsHost && _ready && !ReferenceEquals(document, _pushedDocument))
        {
            _pushedDocument = document;
            Post("doc:" + JsonSerializer.Serialize(new DocumentMessage(document.Html, document.Source, document.FromEditor, _token), PreviewJsonContext.Default.DocumentMessage));
        }
    }

    private void PushMode()
    {
        var mode = new ModeMessage(IsHybrid, IsEditable, SpellCheck);
        if (IsHost && _web is not null)
        {
            _web.IsTabStop = mode.Hybrid && mode.Editable; // Tab reaches the editor, never the plain preview
        }

        if (IsHost && _ready && mode != _pushedMode)
        {
            _pushedMode = mode;
            Post("mode:" + JsonSerializer.Serialize(mode, PreviewJsonContext.Default.ModeMessage));
        }
    }

    private void PushTheme()
    {
        if (IsHost && _ready)
        {
            string theme = ActualTheme == ElementTheme.Dark ? "dark" : "light";
            if (theme != _pushedTheme)
            {
                _pushedTheme = theme;
                Post("theme:" + theme);
            }
        }
    }
}
