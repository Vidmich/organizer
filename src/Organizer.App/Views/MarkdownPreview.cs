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

    private static string BuildShell() => $$$"""
        <!DOCTYPE html>
        <html>
        <head>
        <meta charset="utf-8">
        <base href="https://{{{VirtualHost}}}/">
        <style>
        :root {
          --fg: #1b1b1b; --fg2: #5c5c5c; --link: #005fb8; --border: #e0e0e0; --code-bg: #ebebeb;
          --quote: #8a8a8a; --table-alt: #f7f7f7; --mark: #fff3a3; --active: rgba(0, 95, 184, 0.06); --md: #a0a0a0;
        }
        html[data-theme="dark"] {
          color-scheme: dark;
          --fg: #f0f0f0; --fg2: #a6a6a6; --link: #4cc2ff; --border: #3a3a3a; --code-bg: #333333;
          --quote: #8a8a8a; --table-alt: #262626; --mark: #6b5d1a; --active: rgba(76, 194, 255, 0.08); --md: #7c7c7c;
        }
        html, body { background: transparent; margin: 0; }
        body {
          color: var(--fg); font: 14px/1.6 "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif;
          padding: 4px 16px 24px 16px; word-wrap: break-word; overflow-wrap: break-word;
        }
        body.hybrid { min-height: calc(100vh - 28px); box-sizing: border-box; cursor: text; }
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
        body.hybrid input[type=checkbox] { cursor: pointer; }
        hr { border: 0; border-top: 1px solid var(--border); margin: 1.4em 0; }
        table { border-collapse: collapse; max-width: 100%; }
        th, td { border: 1px solid var(--border); padding: 5px 10px; text-align: left; vertical-align: top; }
        th { font-weight: 600; } tbody tr:nth-child(even) { background: var(--table-alt); }
        img { max-width: 100%; height: auto; }
        mark { background: var(--mark); color: inherit; }
        del { color: var(--fg2); }
        .footnotes { font-size: 0.9em; color: var(--fg2); }
        .empty { color: var(--fg2); font-style: italic; }

        /* The block being edited: its raw Markdown in a text area that grows with its content. The text is drawn by a
           layer behind the text area, which shows only its caret, so that the Markdown markers can be dimmed. */
        .edit {
          position: relative; margin: 0 0 0.9em; border-left: 2px solid var(--link); border-radius: 0 4px 4px 0; background: var(--active);
          white-space: pre-wrap; word-wrap: break-word; overflow-wrap: break-word;
        }
        .edit > * {
          display: block; width: 100%; box-sizing: border-box; margin: 0; padding: 2px 8px 2px 6px; border: 0;
          font: inherit; line-height: inherit; white-space: inherit; word-wrap: inherit; overflow-wrap: inherit;
        }
        .edit > .layer { position: absolute; inset: 0; overflow: hidden; pointer-events: none; color: var(--fg); }
        .edit > textarea { position: relative; background: transparent; color: transparent; caret-color: var(--fg); resize: none; overflow: hidden; outline: none; }
        .edit .md { color: var(--md); }
        .edit.h1, .edit.h2, .edit.h3, .edit.h4, .edit.h5, .edit.h6 {
          font-family: "Segoe UI Variable Display", "Segoe UI", system-ui, sans-serif; font-weight: 600; line-height: 1.3; margin: 1.4em 0 0.5em;
        }
        .edit.h1 { font-size: 1.7em; } .edit.h2 { font-size: 1.4em; } .edit.h3 { font-size: 1.2em; } .edit.h4 { font-size: 1.05em; }
        .edit.mono { font-family: "Cascadia Mono", "Cascadia Code", Consolas, monospace; font-size: 0.92em; }
        .edit.pre { background: var(--code-bg); border-radius: 6px; }
        .edit.pre > * { padding: 10px 12px; }
        .edit.hr { margin: 1.4em 0; }
        li > .edit { margin: 0; }
        li.editing { list-style: none; margin-left: -1.6em; }
        li.editing.task-list-item { margin-left: -1.6em; }
        blockquote > .edit { color: var(--fg); }
        #mirror { position: absolute; top: 0; left: -10000px; visibility: hidden; white-space: pre-wrap; word-wrap: break-word; overflow-wrap: break-word; box-sizing: border-box; }
        </style>
        </head>
        <body>
        <div id="content"></div>
        <div id="mirror"></div>
        <script>
        (function () {
          const content = document.getElementById('content');
          const mirror = document.getElementById('mirror');
          const host = window.chrome && window.chrome.webview;
          if (!host) { return; }

          const mode = { hybrid: false, editable: true, spellCheck: false };
          let token = 0;
          let lines = [];          // the source lines; kept current by the page while a block is being edited
          let edit = null;         // { start, after, box, ta, layer, initial, original, insertedBefore, insertedAfter, sent }
          let pendingCommit = null; // the body sent when a block was left, until its rendering arrives; older renderings are skipped meanwhile
          let needsRefresh = false; // the next rendering from the editor is applied even while editing (a block is not where it belongs)
          let moving = false;      // the text area is being re-mounted: not a real blur

          function canEdit() { return mode.hybrid && mode.editable; }
          window.addEventListener('error', function (e) { host.postMessage('error:' + e.message + ' @' + e.lineno); });

          // ----- messages -----
          host.addEventListener('message', function (e) {
            const m = String(e.data);
            if (m.startsWith('doc:')) {
              applyDocument(JSON.parse(m.substring(4)));
            } else if (m.startsWith('mode:')) {
              applyMode(JSON.parse(m.substring(5)));
            } else if (m.startsWith('theme:')) {
              document.documentElement.dataset.theme = m.substring(6);
            } else if (m === 'scroll:top') {
              window.scrollTo(0, 0);
            } else if (m === 'focus') {
              focusFirst();
            }
          });

          function send(commit) {
            const text = lines.join('\n');
            if (commit) { pendingCommit = text; }
            host.postMessage('edit:' + JSON.stringify({ token: token, text: text, commit: !!commit }));
          }

          function applyDocument(doc) {
            if (doc.token !== token) {
              if (edit) { discardEdit(); }
              token = doc.token;
              pendingCommit = null;
            } else if (!doc.fromEditor) {
              if (edit) { discardEdit(); } // the body changed elsewhere (reload, another program): the block being edited is gone
              pendingCommit = null;
            } else if (pendingCommit !== null) {
              // Only the rendering of the last commit is current: one of an earlier commit or of keystrokes
              // before it would put the screen (and the lines) back to before that change.
              if (doc.source !== pendingCommit) { return; }
              pendingCommit = null;
            } else if (edit && !needsRefresh) {
              return; // echo of our own keystrokes; the screen is refreshed when the block is left
            }
            moving = true;
            try {
              render(doc.html, doc.source);
              if (edit) { remount(); }
            } finally {
              moving = false;
            }
          }

          function placeholder() {
            return '<p class="empty">' + (canEdit() ? 'Click here to start writing.' : 'Nothing to preview yet.') + '</p>';
          }

          function render(html, source) {
            content.innerHTML = html.length ? html : placeholder();
            lines = source.length ? source.split('\n') : [];
            needsRefresh = false;
            applyCheckboxes();
          }

          function applyMode(m) {
            Object.assign(mode, m);
            document.body.classList.toggle('hybrid', canEdit());
            if (!canEdit() && edit) { commit(); }
            applyCheckboxes();
            const empty = content.querySelector('p.empty');
            if (empty) { empty.textContent = canEdit() ? 'Click here to start writing.' : 'Nothing to preview yet.'; }
          }

          function applyCheckboxes() {
            content.querySelectorAll('input[type=checkbox]').forEach(function (cb) { cb.disabled = !canEdit(); });
          }

          // ----- blocks -----
          // The innermost element with line numbers under el (a list item's own text rather than the item with its sub-list).
          function leafOf(el) {
            let leaf = el && el.closest('[data-line]');
            while (leaf) {
              const inner = leaf.querySelector('[data-line]');
              if (!inner) { break; }
              leaf = inner;
            }
            return leaf;
          }

          // The element the text area replaces: a code block's <pre>, otherwise the leaf itself.
          function unitElement(leaf) {
            if (leaf.tagName === 'CODE' && leaf.parentElement && leaf.parentElement.tagName === 'PRE') { return leaf.parentElement; }
            return leaf;
          }

          // The line numbers on the blocks are kept current (see shiftLines), so this is only a safety clamp.
          function lineRange(leaf) {
            const s = +leaf.dataset.line, e = +leaf.dataset.lineEnd;
            return { s: Math.max(0, Math.min(s, lines.length)), e: Math.max(-1, Math.min(e, lines.length - 1)) };
          }

          // `lines` gained or lost `d` lines at line `at`: the blocks on screen from there on (including
          // the ones that only end there) are renumbered, so several changes can wait for the next render
          // without their line numbers going stale. A block that changed keeps its first line (keepStart).
          function shiftLines(at, d, keepStart) {
            if (!d) { return; }
            content.querySelectorAll('[data-line]').forEach(function (el) {
              const s = +el.dataset.line, e = +el.dataset.lineEnd;
              if (keepStart ? s > at : s >= at) { el.dataset.line = s + d; }
              if (e >= at) { el.dataset.lineEnd = e + d; }
            });
          }

          function leaves() {
            return Array.from(content.querySelectorAll('[data-line]')).filter(function (el) { return !el.querySelector('[data-line]'); });
          }

          function classFor(el) {
            const tag = el.tagName.toLowerCase();
            if (/^h[1-6]$/.test(tag)) { return tag; }
            if (tag === 'pre') { return 'mono pre'; }
            if (tag === 'table') { return 'mono'; }
            if (tag === 'hr') { return 'hr'; }
            return '';
          }

          // ----- editing -----
          function openAt(leaf, caret) {
            if (!canEdit() || !leaf) { return; }
            commit();
            const range = lineRange(leaf);
            const el = unitElement(leaf);
            const text = lines.slice(range.s, range.e + 1).join('\n');
            const ed = createEditor(text, classFor(el));
            edit = { start: range.s, after: lines.length - (range.e + 1), box: ed.box, ta: ed.ta, layer: ed.layer, initial: text, original: el, insertedBefore: 0, insertedAfter: 0, sent: false };
            mount(ed.box, el);
            placeCaret(ed.ta, caret, leaf);
          }

          // A new, empty block whose first line is `at`; blank lines keep it apart from its neighbours.
          function openNew(at) {
            if (!canEdit()) { return; }
            const before = lines.slice(0, at), tail = lines.slice(at);
            const insertedBefore = before.length && before[before.length - 1].trim() !== '' ? 1 : 0;
            const insertedAfter = tail.length && tail[0].trim() !== '' ? 1 : 0;
            lines = before.concat(insertedBefore ? [''] : [], insertedAfter ? [''] : [], tail);
            shiftLines(at, insertedBefore + insertedAfter, false);
            openBlank(at + insertedBefore, tail.length + insertedAfter, insertedBefore, insertedAfter, false, null);
          }

          // An empty block at line `start` with `after` lines behind it, placed where its lines fall among the blocks on
          // screen; after `afterEl` instead while the block just left is still on screen (its rendering is on its way).
          function openBlank(start, after, insertedBefore, insertedAfter, sent, afterEl) {
            const empty = content.querySelector('p.empty');
            if (empty) { empty.remove(); }
            const ed = createEditor('', '');
            edit = { start: start, after: after, box: ed.box, ta: ed.ta, layer: ed.layer, initial: '', original: null, insertedBefore: insertedBefore, insertedAfter: insertedAfter, sent: sent };
            if (afterEl && afterEl.isConnected) { afterEl.after(ed.box); } else { placeBlank(ed.box, start); }
            autosize(ed.ta);
            focusTextarea(ed.ta);
          }

          // Puts the text area of an empty block among the blocks on screen, where line `start` falls.
          function placeBlank(box, start) {
            const all = leaves();
            const next = all.find(function (el) { return lineRange(el).s >= start; });
            const prev = all.filter(function (el) { return lineRange(el).e < start; }).pop();
            const target = next ? topLevel(unitElement(next)) : null;
            if (target && prev && target.contains(prev)) {
              unitElement(prev).after(box); // between two items of one list: under the first until the next render
              needsRefresh = true;
            } else {
              content.insertBefore(box, target);
            }
          }

          function topLevel(el) {
            while (el.parentElement && el.parentElement !== content) { el = el.parentElement; }
            return el;
          }

          function createEditor(text, cls) {
            const box = document.createElement('div');
            box.className = 'edit ' + cls;
            const layer = document.createElement('div');
            layer.className = 'layer';
            const ta = document.createElement('textarea');
            ta.spellcheck = !!mode.spellCheck;
            ta.rows = 1;
            ta.value = text;
            ta.addEventListener('input', onInput);
            ta.addEventListener('blur', function () { if (!moving) { commit(); } });
            ta.addEventListener('keydown', onKeyDown);
            box.appendChild(layer);
            box.appendChild(ta);
            paint(ta, layer);
            return { box: box, ta: ta, layer: layer };
          }

          function mount(box, el) {
            el.replaceWith(box);
            const li = box.closest('li');
            if (li) { li.classList.add('editing'); }
            autosize(box.lastElementChild);
          }

          function unmount(box, original) {
            const li = box.closest('li');
            if (li) { li.classList.remove('editing'); }
            if (original) { box.replaceWith(original); } else { box.remove(); }
          }

          function focusTextarea(ta) {
            moving = true;
            try { ta.focus({ preventScroll: true }); } finally { moving = false; }
          }

          function syncLines() {
            const before = lines.slice(0, edit.start);
            const tail = edit.after ? lines.slice(lines.length - edit.after) : [];
            lines = before.concat(edit.ta.value.split('\n'), tail);
          }

          function onInput(e) {
            edit.sent = true;
            syncLines();
            paint(edit.ta, edit.layer);
            autosize(e.target);
            send(false);
          }

          // Leaves the block: its raw text goes back to being rendered.
          function commit() {
            if (!edit) { return; }
            const current = edit;
            edit = null;
            const changed = current.ta.value !== current.initial;
            unmount(current.box, current.original);
            if (changed) {
              // An existing block owned its initial lines; a new one owned none until something was typed.
              const was = current.original ? current.initial.split('\n').length : 0;
              shiftLines(current.start, current.ta.value.split('\n').length - was, !!current.original);
              send(true);
            } else {
              if (!current.original) { // a new block that stayed empty: its line and the blank lines around it go
                const at = current.start - current.insertedBefore;
                lines = lines.slice(0, at).concat(lines.slice(lines.length - current.after + current.insertedAfter));
                shiftLines(at, -(current.insertedBefore + current.insertedAfter), false); // the blocks were never numbered with the block's own line
              }
              if (current.sent) { send(true); } // the editor saw what was typed and deleted, or the blank lines
            }
            if (!content.childElementCount) { content.innerHTML = placeholder(); }
          }

          // Enter on an empty line finishes the block: it is rendered again and a new block is opened where the caret was.
          function finishOnEmptyLine(ta) {
            if (ta.selectionStart !== ta.selectionEnd || edit.box.classList.contains('pre')) { return false; }
            const b = lineBounds(ta);
            if (ta.value.substring(b.from, b.to).trim() !== '') { return false; }
            if (ta.value.trim() !== '') { finishBlock(ta, b); }
            return true; // an empty block gains nothing from more empty lines
          }

          function finishBlock(ta, b) {
            const value = ta.value;
            const k = (value.substring(0, b.from).match(/\n/g) || []).length; // the empty line's index within the block
            const rest = b.to < value.length ? value.substring(b.to + 1).split('\n') : null; // the block's lines below it
            const tail = edit.after ? lines.slice(lines.length - edit.after) : [];
            const following = rest ? rest[0] : tail[0];
            const insertedAfter = following !== undefined && following.trim() !== '' ? 1 : 0;
            if (insertedAfter) { ta.value = value.substring(0, b.to) + '\n' + value.substring(b.to); }
            syncLines();
            const start = edit.start + k + 1;
            const after = edit.after + insertedAfter + (rest ? rest.length : 0);
            const original = edit.original;
            commit();
            const sent = pendingCommit !== null; // the block just left changed: its rendering is on its way
            openBlank(start, after, rest ? 0 : 1, insertedAfter, sent, sent ? original : null);
          }

          function discardEdit() {
            const current = edit;
            edit = null;
            unmount(current.box, current.original);
          }

          // A fresh rendering arrived while a block is being edited: keep the text area, in its place in the new blocks.
          function remount() {
            const current = edit;
            const ta = current.ta;
            const selStart = ta.selectionStart, selEnd = ta.selectionEnd;
            const endInDom = lines.length - current.after - 1; // lines are the fresh rendering's here
            syncLines();
            const hit = leaves().filter(function (el) {
              const s = +el.dataset.line, e = +el.dataset.lineEnd;
              return e >= current.start && s <= endInDom;
            }).map(unitElement).filter(function (el, i, all) { return all.indexOf(el) === i; });
            if (hit.length) {
              current.original = hit[0];
              hit.slice(1).forEach(function (el) { el.remove(); });
              mount(current.box, hit[0]);
            } else {
              const empty = content.querySelector('p.empty');
              if (empty) { empty.remove(); }
              current.original = null;
              placeBlank(current.box, current.start);
              autosize(ta);
            }
            ta.focus({ preventScroll: true });
            ta.setSelectionRange(selStart, selEnd);
          }

          function autosize(ta) {
            ta.style.height = 'auto';
            ta.style.height = ta.scrollHeight + 'px';
          }

          // ----- caret -----
          function placeCaret(ta, caret, leaf) {
            let pos = ta.value.length;
            if (caret === 'start') {
              pos = 0;
            } else if (caret && typeof caret === 'object') {
              pos = mapCaret(ta.value, leaf.textContent, caret.rendered);
            } else if (/(^|\n)\s*(```|~~~)[^\n]*$/.test(ta.value)) {
              pos = ta.value.lastIndexOf('\n'); // a fenced block: before the closing fence, not after it
            }
            focusTextarea(ta);
            ta.setSelectionRange(pos, pos);
          }

          // Where in the leaf's rendered text the click landed.
          function caretFromPoint(x, y, leaf) {
            const range = document.caretRangeFromPoint(x, y);
            if (!range || !leaf.contains(range.startContainer)) { return 'end'; }
            const walker = document.createTreeWalker(leaf, NodeFilter.SHOW_TEXT);
            let offset = 0, node;
            while ((node = walker.nextNode())) {
              if (node === range.startContainer) {
                const rendered = offset + range.startOffset;
                const text = leaf.textContent;
                // past the end of a code block: on its last line, not after the newline that closes it
                return { rendered: rendered >= text.length && text.endsWith('\n') ? text.length - 1 : rendered };
              }
              offset += node.data.length;
            }
            return 'end';
          }

          // Source offset of the rendered-text offset: walks the source, consuming rendered characters as they appear in it.
          function mapCaret(source, rendered, offset) {
            let i = 0, j = 0;
            while (i < source.length && j < offset) {
              if (source[i] === rendered[j]) { j++; }
              i++;
            }
            return i;
          }

          // Is the caret on the first / last visual line of the text area? Measured on a mirror element.
          function caretEdges(ta) {
            const cs = getComputedStyle(ta);
            ['fontFamily', 'fontSize', 'fontWeight', 'fontStyle', 'lineHeight', 'letterSpacing', 'wordSpacing', 'paddingTop', 'paddingRight', 'paddingBottom', 'paddingLeft']
              .forEach(function (p) { mirror.style[p] = cs[p]; });
            mirror.style.borderLeft = cs.borderLeftWidth + ' solid transparent';
            mirror.style.width = ta.getBoundingClientRect().width + 'px';
            const pos = ta.selectionStart;
            mirror.textContent = '\u200b';
            const one = mirror.offsetHeight;
            mirror.textContent = ta.value.substring(0, pos) + '\u200b';
            const before = mirror.offsetHeight;
            mirror.textContent = ta.value + '\u200b';
            const all = mirror.offsetHeight;
            return { first: before <= one, last: before >= all };
          }

          // ----- keyboard -----
          function onKeyDown(e) {
            const ta = e.target;
            if (e.key === 'Escape') {
              e.preventDefault();
              commit();
            } else if (e.key === 'Tab' && !e.ctrlKey && !e.altKey) {
              e.preventDefault();
              if (e.shiftKey) { outdent(ta); } else { indent(ta); }
            } else if (e.key === 'Enter' && !e.shiftKey && !e.ctrlKey && !e.altKey) {
              if (continueList(ta) || finishOnEmptyLine(ta)) { e.preventDefault(); }
            } else if (e.ctrlKey && !e.altKey && (e.key === 'b' || e.key === 'B')) {
              e.preventDefault();
              wrap(ta, '**');
            } else if (e.ctrlKey && !e.altKey && (e.key === 'i' || e.key === 'I')) {
              e.preventDefault();
              wrap(ta, '_');
            } else if (e.key === 'ArrowUp' && !e.shiftKey && !e.ctrlKey && !e.altKey) {
              if (caretEdges(ta).first) { e.preventDefault(); moveTo(-1); }
            } else if (e.key === 'ArrowDown' && !e.shiftKey && !e.ctrlKey && !e.altKey) {
              if (caretEdges(ta).last) { e.preventDefault(); moveTo(1); }
            }
          }

          document.addEventListener('keydown', function (e) {
            if (e.ctrlKey && !e.altKey && (e.key === 's' || e.key === 'S')) {
              e.preventDefault();
              commit();
              host.postMessage('key:save');
            }
          });

          function insertText(ta, text) {
            document.execCommand('insertText', false, text); // undoable, unlike setting value
          }

          function wrap(ta, marker) {
            const start = ta.selectionStart, end = ta.selectionEnd;
            const selected = ta.value.substring(start, end);
            if (selected.length >= 2 * marker.length && selected.startsWith(marker) && selected.endsWith(marker)) {
              const inner = selected.substring(marker.length, selected.length - marker.length);
              insertText(ta, inner);
              ta.setSelectionRange(start, start + inner.length);
              return;
            }
            insertText(ta, marker + selected + marker);
            ta.setSelectionRange(start + marker.length, start + marker.length + selected.length);
          }

          function lineBounds(ta) {
            const v = ta.value;
            const from = v.lastIndexOf('\n', ta.selectionStart - 1) + 1;
            let to = v.indexOf('\n', ta.selectionEnd);
            if (to < 0) { to = v.length; }
            return { from: from, to: to };
          }

          function indent(ta) {
            const start = ta.selectionStart, end = ta.selectionEnd;
            if (ta.value.substring(start, end).indexOf('\n') < 0) {
              insertText(ta, '  ');
              return;
            }
            const b = lineBounds(ta);
            const block = ta.value.substring(b.from, b.to);
            const indented = '  ' + block.replace(/\n/g, '\n  ');
            ta.setSelectionRange(b.from, b.to);
            insertText(ta, indented);
            ta.setSelectionRange(b.from, b.from + indented.length);
          }

          function outdent(ta) {
            const b = lineBounds(ta);
            const block = ta.value.substring(b.from, b.to);
            const outdented = block.replace(/(^|\n) {1,2}/g, '$1');
            if (outdented === block) { return; }
            const start = ta.selectionStart, end = ta.selectionEnd;
            ta.setSelectionRange(b.from, b.to);
            insertText(ta, outdented);
            if (start === end) {
              const pos = Math.max(b.from, start - (block.length - outdented.length));
              ta.setSelectionRange(pos, pos);
            } else {
              ta.setSelectionRange(b.from, b.from + outdented.length);
            }
          }

          // Enter inside a list item starts the next item; Enter on an empty item ends the list, and the block with it.
          function continueList(ta) {
            if (ta.selectionStart !== ta.selectionEnd || edit.box.classList.contains('pre')) { return false; }
            const b = lineBounds(ta);
            const line = ta.value.substring(b.from, b.to);
            const m = /^(\s*)([-*+]|\d+)([.)]?)(\s+)(\[[ xX]\]\s+)?/.exec(line);
            if (!m || (/\d/.test(m[2]) && !m[3])) { return false; }
            if (line.trimEnd() === m[0].trimEnd()) {
              ta.setSelectionRange(b.from, b.to);
              insertText(ta, '');
              if (ta.value.trim() !== '') { finishBlock(ta, lineBounds(ta)); }
              return true;
            }
            const marker = m[3] ? (parseInt(m[2], 10) + 1) + m[3] : m[2];
            insertText(ta, '\n' + m[1] + marker + m[4] + (m[5] ? '[ ] ' : ''));
            return true;
          }

          // Up from the first line / Down from the last line: the neighbouring block.
          function moveTo(direction) {
            const box = edit.box;
            const all = Array.from(content.querySelectorAll('[data-line], div.edit')).filter(function (el) {
              return el === box || !el.querySelector('[data-line]');
            });
            const index = all.indexOf(box);
            let target = null;
            for (let i = index + direction; i >= 0 && i < all.length; i += direction) {
              if (all[i] !== box && !all[i].contains(box)) { target = all[i]; break; }
            }
            if (!target) { return; }
            openAt(target, direction < 0 ? 'end' : 'start');
          }

          function focusFirst() {
            if (!canEdit() || edit) { return; }
            const first = leaves()[0];
            if (first) { openAt(first, 'start'); } else { openNew(lines.length); }
          }

          // ----- clicks -----
          content.addEventListener('click', function (e) {
            const a = e.target.closest('a[href]');
            if (a) {
              const href = a.getAttribute('href') || '';
              if (href.startsWith('#')) { return; }
              e.preventDefault();
              host.postMessage('link:' + href);
              return;
            }
            if (!canEdit() || (edit && e.target === edit.ta)) { return; }
            if (e.target.matches('input[type=checkbox]')) {
              toggleTask(e.target);
              return;
            }
            const selection = window.getSelection();
            if (selection && !selection.isCollapsed) { return; } // text was selected to be copied
            openAtPoint(e.clientX, e.clientY);
          });

          document.body.addEventListener('click', function (e) {
            if (e.target === document.body && canEdit()) { openAtPoint(e.clientX, e.clientY); }
          });

          function openAtPoint(x, y) {
            commit();
            const target = document.elementFromPoint(x, y) || content;
            const hit = target.closest('[data-line]');
            if (hit && !hit.querySelector('[data-line]')) {
              openAt(hit, caretFromPoint(x, y, hit));
              return;
            }
            const near = nearestLeaf(y, hit || content);
            if (near) { openAt(near.leaf, near.caret); } else { openNew(lines.length); }
          }

          // A click between blocks: the block above it (below the last block of the document: a new one).
          function nearestLeaf(y, scope) {
            const all = leaves().filter(function (el) { return scope.contains(el); });
            let above = null;
            for (const el of all) {
              const r = el.getBoundingClientRect();
              if (r.top <= y && y <= r.bottom) { return { leaf: el, caret: 'end' }; }
              if (r.bottom < y) { above = el; }
            }
            if (!above) { return all.length ? { leaf: all[0], caret: 'start' } : null; }
            if (scope === content && above === all[all.length - 1]) { return null; }
            return { leaf: above, caret: 'end' };
          }

          function toggleTask(cb) {
            const leaf = leafOf(cb);
            if (!leaf) { return; }
            commit();
            const range = lineRange(leaf);
            const line = lines[range.s];
            const toggled = line.replace(/^(\s*(?:[-*+]|\d+[.)])\s+\[)([ xX])\]/, function (_, p, c) { return p + (c === ' ' ? 'x' : ' ') + ']'; });
            if (toggled === line) { return; }
            lines[range.s] = toggled;
            send(true);
          }

          // ----- markers -----
          // The layer behind the text area: the same text, Markdown markers dimmed.
          function paint(ta, layer) {
            layer.innerHTML = highlight(ta.value) + '\n';
          }

          function esc(s) { return s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;'); }
          function md(s) { return '<span class="md">' + esc(s) + '</span>'; }

          const fenceLine = /^\s*(```|~~~)/;
          const ruleLine = /^\s*([-*_])(\s*\1){2,}\s*$/;
          const setextLine = /^\s*=+\s*$/;
          const delimiterLine = /^\s*\|?(\s*:?-+:?\s*\|)*\s*:?-+:?\s*\|?\s*$/;
          const prefixMarker = /^\s*(?:>\s?|#{1,6}(?=\s|$)\s*|[-*+](?=\s)\s*(?:\[[ xX]\](?=\s)\s*)?|\d+[.)](?=\s)\s*)/;
          const inlineMarker = /(\\[^\n])|(`+)([\s\S]*?)\2(?!`)|(!?\[)([^\]\n]*)(\]\([^)\n]*\)|\]\[[^\]\n]*\])|\*{1,3}|(?<![A-Za-z0-9])_{1,3}|_{1,3}(?![A-Za-z0-9])|~{1,2}|==|\||`+/g;

          function highlight(text) {
            return text.split('\n').map(highlightLine).join('\n');
          }

          function highlightLine(line) {
            if (fenceLine.test(line) || ruleLine.test(line) || setextLine.test(line) || delimiterLine.test(line)) { return md(line); }
            let out = '', rest = line, m;
            while ((m = prefixMarker.exec(rest))) {
              out += md(m[0]);
              rest = rest.substring(m[0].length);
              if (m[0].trimStart()[0] === '#') { break; }
            }
            return out + highlightInline(rest);
          }

          function highlightInline(text) {
            const re = new RegExp(inlineMarker.source, 'g');
            let out = '', last = 0, m;
            while ((m = re.exec(text))) {
              out += esc(text.substring(last, m.index));
              last = m.index + m[0].length;
              if (m[1]) {
                out += esc(m[1]);
              } else if (m[2]) {
                out += md(m[2]) + esc(m[3]) + md(m[2]);
              } else if (m[4]) {
                out += md(m[4]) + highlightInline(m[5]) + md(m[6]);
              } else {
                out += md(m[0]);
              }
            }
            return out + esc(text.substring(last));
          }

          host.postMessage('ready');
        })();
        </script>
        </body>
        </html>
        """;
}
