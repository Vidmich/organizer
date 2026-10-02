using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.Core;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// The commands of the tree, the toolbar and the context menus (new, rename, delete,
/// open, copy link, ...).
/// </summary>
public sealed partial class MainViewModel
{
    // ----- commands ----------------------------------------------------------------------------

    [RelayCommand]
    private Task NewProject() => RunAsync("Create project", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        string? name = await _dialogs.PromptAsync("New project", "Name", primaryText: "Create", validate: text =>
            ValidateName(text, folder => repo.FindProject(folder) is null ? null : $"A project named '{folder}' already exists."));
        if (name is null)
        {
            return;
        }

        Project project = await repo.CreateProjectAsync(name);
        ProjectNodeVm node = EnsureProjectNode(project);
        node.IsExpanded = true;
        SelectNode(node);
    });

    /// <summary>
    /// Creates a list in <paramref name="project"/> right away, named after its type ("Notes", or
    /// "Notes 2" when taken) and selects it; the user renames it in the tree (F2) if they want
    /// another name. Called from the project node's "New list ▸" menu.
    /// </summary>
    public Task NewListAsync(ProjectNodeVm project, ListType type) => NewListAsync(project.Model, type);

    /// <summary>Creates a list in <paramref name="project"/> (see the node overload); used by the project page.</summary>
    public Task NewListAsync(Project project, ListType type) => RunAsync("Create list", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        ItemList list = await repo.CreateListAsync(project, repo.NextListName(project, type), type);
        ListNodeVm? node = EnsureListNode(list); // open, so the "+ New item" row shows right away
        if (node is not null)
        {
            node.Project.IsExpanded = true;
        }

        SelectNode(node);
    });

    /// <summary>Creates an item in the list of <paramref name="node"/> (or of the current selection when null).</summary>
    [RelayCommand]
    private Task NewItem(TreeNodeViewModel? node) => RunAsync("Create item", async () =>
    {
        node ??= SelectedNode;
        ListNodeVm? list = ListOf(node);
        if (list is null)
        {
            ShowMessage(InfoBarSeverity.Informational, "Select a list first", "New items are created in the selected list.");
            return;
        }

        Item template = Item.CreateFor(list.Model.Type);
        switch (node)
        {
            case ItemNodeVm selected when template.CanBeNested:
                // Like the list page: a new task starts in the selected milestone, or the selected
                // task's milestone (a sibling of it).
                template.ParentId = selected.IsMilestone ? selected.Model.Id : (selected.Parent as ItemNodeVm)?.Model.Id;
                break;
            case ItemNodeVm selected:
                template.Folder = selected.Model.Folder; // a new note lands next to the selected one
                break;
            case FolderNodeVm folder:
                template.Folder = folder.Model;
                break;
        }

        await StartDraftAsync(list.Model, template);
    });

    /// <summary>Creates an item nested under <paramref name="target"/> (a milestone): the context menu's "New task inside".</summary>
    [RelayCommand]
    private Task NewChildItem(TreeNodeViewModel? target) => RunAsync("Create item", async () =>
    {
        if (target is not ItemNodeVm { CanHoldItems: true } node)
        {
            return;
        }

        Item template = Item.CreateFor(node.List.Model.Type);
        template.ParentId = node.Model.Id;
        await StartDraftAsync(node.List.Model, template);
    });

    /// <summary>
    /// "New folder" on a notes list or a folder node (or the selection): asks for a name and creates
    /// the folder inside <paramref name="node"/>'s folder / list, then selects it.
    /// </summary>
    [RelayCommand]
    private Task NewFolder(TreeNodeViewModel? node) => RunAsync("Create folder", async () =>
    {
        node ??= SelectedNode;
        (ItemList? list, NoteFolder? parent) = FolderTargetOf(node);
        if (list is null || list.Type != ListType.Notes)
        {
            ShowMessage(InfoBarSeverity.Informational, "Select a notes list first", "Folders are created in the selected notes list or folder.");
            return;
        }

        NoteFolder? folder = await CreateFolderAsync(list, parent);
        if (folder is not null && FindListNode(list)?.FindFolder(folder) is { } created)
        {
            SelectNode(created);
        }
    });

    /// <summary>Prompts for a name and creates a folder under <paramref name="parent"/> (null = the top level of <paramref name="list"/>); null when cancelled. Used by the tree and the list page.</summary>
    public async Task<NoteFolder?> CreateFolderAsync(ItemList list, NoteFolder? parent)
    {
        ArgumentNullException.ThrowIfNull(list);
        IOrganizerRepository repo = RequireRepository();
        IList<NoteFolder> siblings = parent?.Folders ?? list.Folders;
        string where = parent is null ? $"list '{list.Name}'" : $"folder '{parent.Name}'";
        string? name = await _dialogs.PromptAsync("New folder", "Name", repo.NextFolderName(list, parent), primaryText: "Create", validate: text =>
            ValidateName(text, folder => siblings.Any(f => f.Name.Equals(folder, StringComparison.OrdinalIgnoreCase)) ? $"A folder named '{folder}' already exists in {where}." : null));
        if (name is null)
        {
            return null;
        }

        NoteFolder folder = await repo.CreateFolderAsync(list, parent, name);
        EnsureFolderNode(list, folder);
        return folder;
    }

    /// <summary>The list and folder a new folder (or note) goes into when created from <paramref name="node"/>.</summary>
    private static (ItemList? List, NoteFolder? Parent) FolderTargetOf(TreeNodeViewModel? node) => node switch
    {
        FolderNodeVm folder => (folder.List.Model, folder.Model),
        ItemNodeVm item => (item.List.Model, item.Model.Folder),
        _ => (ListOf(node)?.Model, null),
    };

    /// <summary>
    /// Opens the editor for a new item of <paramref name="template"/>'s kind in <paramref name="list"/>
    /// with a default title ("Note #3") and the caret in the body; used by the tree (Ctrl+N, the
    /// "+ New note" row) and by the list page's buttons. The item is created on the first save
    /// (<see cref="CommitDraftAsync"/>); leaving the editor untouched creates nothing. The tree
    /// selection stays where it is until then.
    /// </summary>
    public async Task StartDraftAsync(ItemList list, Item template)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(template);
        RequireRepository();
        if (!await _navigation.ConfirmLeaveAsync())
        {
            return;
        }

        template.Title = ItemPageViewModel.DefaultTitle(template, list.NextId);
        RequestContentFocus();
        _navigation.NavigateToDraft(new ItemDraft(list, template));
    }

    /// <summary>
    /// Creates a draft's item in its list (first save in the editor), adds and selects its tree node.
    /// The editor keeps showing the same instance, so only the navigation target is retargeted.
    /// </summary>
    public async Task<Item> CommitDraftAsync(ItemList list, Item draft)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(draft);
        IOrganizerRepository repo = RequireRepository();
        Item item = await repo.CreateItemAsync(list, draft);

        _suppressNavigation = true; // the page already shows the item; selecting its node must not re-navigate
        try
        {
            ItemNodeVm? node = EnsureItemNode(list, item);
            if (node is not null && !_leaveCheckPending)
            {
                // Not when the save was the answer to "Create 'Note #3'?" on the way to another node:
                // that navigation is still pending and the selection already points where the user clicked.
                SelectNode(node);
            }
        }
        finally
        {
            _suppressNavigation = false;
        }

        UpdateStatus();
        _navigation.NavigateToItem(item); // same page and instance: just replaces the draft as the current target
        return item;
    }

    [RelayCommand]
    private void Rename(TreeNodeViewModel? node) => (node ?? SelectedNode)?.BeginEdit();

    /// <summary>Applies an inline rename; called by the node when editing ends.</summary>
    public Task RenameNodeAsync(TreeNodeViewModel node, string newName) => RunAsync("Rename", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        switch (node)
        {
            case ProjectNodeVm project:
                await repo.RenameProjectAsync(project.Model, newName);
                break;
            case ListNodeVm list:
                await repo.RenameListAsync(list.Model, newName);
                break;
            case FolderNodeVm folder:
                await repo.RenameFolderAsync(folder.Model, newName);
                break;
            case ItemNodeVm item:
                item.Model.Title = newName;
                await repo.SaveItemAsync(item.Model);
                item.Refresh();
                break;
        }
    });

    [RelayCommand]
    private Task Delete(TreeNodeViewModel? node) => RunAsync("Delete", async () =>
    {
        node ??= SelectedNode;
        if (node is null || !node.CanDelete)
        {
            return;
        }

        IOrganizerRepository repo = RequireRepository();
        (string title, string message) = node switch
        {
            ProjectNodeVm p => ($"Delete project '{p.Name}'?", $"The project and its {Plural(p.Children.Count, "list")} will be moved to the Recycle Bin."),
            ListNodeVm l => ($"Delete list '{l.Name}'?", $"The list and its {Plural(l.ItemCount, "item")} will be moved to the Recycle Bin."),
            FolderNodeVm f => ($"Delete folder '{f.Name}'?", $"The folder with its {f.ContentsText} will be moved to the Recycle Bin."),
            ItemNodeVm { IsMilestone: true, Children.Count: > 0 } m => ($"Delete milestone '{m.Name}'?", $"The file will be moved to the Recycle Bin; its {Plural(m.Children.Count, "task")} become unscheduled."),
            _ => ($"Delete '{node.Name}'?", "The file will be moved to the Recycle Bin."),
        };

        if (!await _dialogs.ConfirmAsync(title, message, "Delete", destructive: true))
        {
            return;
        }

        switch (node)
        {
            case ProjectNodeVm project:
                await repo.DeleteProjectAsync(project.Model);
                break;
            case ListNodeVm list:
                await repo.DeleteListAsync(list.Model);
                break;
            case FolderNodeVm folder:
                await repo.DeleteFolderAsync(folder.Model);
                break;
            case ItemNodeVm item:
                await repo.DeleteItemAsync(item.Model);
                break;
        }

        RemoveNode(node);
        UpdateStatus();
    });

    /// <summary>
    /// Shows <paramref name="list"/>'s page, selecting its tree node; used by the item editor after a
    /// manual save to close the item.
    /// </summary>
    public void ShowList(ItemList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (FindListNode(list) is { } node && !ReferenceEquals(SelectedNode, node))
        {
            SelectNode(node); // navigates through the selection
        }
        else
        {
            _navigation.NavigateToList(list); // no node, or its node is already selected (a draft's list)
        }
    }

    /// <summary>Shows the page of a folder (its notes and sub-folders), selecting its tree node; used by the list page's folder rows.</summary>
    public void ShowFolder(NoteFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (FindListNode(folder.List)?.FindFolder(folder) is { } node && !ReferenceEquals(SelectedNode, node))
        {
            SelectNode(node);
        }
        else
        {
            _navigation.NavigateToFolder(folder);
        }
    }

    /// <summary>Shows where <paramref name="item"/> lives: its folder's page, or its list's.</summary>
    public void ShowLocation(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Folder is { } folder)
        {
            ShowFolder(folder);
        }
        else if (item.List is { } list)
        {
            ShowList(list);
        }
    }

    /// <summary>Confirms and deletes <paramref name="item"/>; used by the item editor's Delete button.</summary>
    public Task DeleteItemAsync(Item item) => RunAsync("Delete", async () =>
    {
        IOrganizerRepository repo = RequireRepository();
        string name = item.Title.Length == 0 ? $"#{item.Id}" : item.Title;
        if (!await _dialogs.ConfirmAsync($"Delete '{name}'?", "The file will be moved to the Recycle Bin.", "Delete", destructive: true))
        {
            return;
        }

        ItemNodeVm? node = item.List is null ? null : FindListNode(item.List)?.FindItem(item);
        await repo.DeleteItemAsync(item);
        RemoveNode(node);
        UpdateStatus();
    });

    /// <summary>
    /// Asks the next page to take keyboard focus (Enter / double-click on an item, as opposed to
    /// arrow-key navigation in the tree, which keeps the focus there).
    /// </summary>
    public void RequestContentFocus(object? target = null)
    {
        _contentFocusRequested = true;
        ContentFocusRequested?.Invoke(this, target);
    }

    /// <summary>Raised by <see cref="RequestContentFocus"/>; a page that already shows the target focuses itself.</summary>
    public event EventHandler<object?>? ContentFocusRequested;

    /// <summary>Returns and clears the pending focus request; called by the page once it is loaded.</summary>
    public bool TakeContentFocusRequest()
    {
        bool requested = _contentFocusRequested;
        _contentFocusRequested = false;
        return requested;
    }

    /// <summary>Enter / double-click: shows the node's page (projects toggle instead).</summary>
    [RelayCommand]
    private void Open(TreeNodeViewModel? node)
    {
        node ??= SelectedNode;
        switch (node)
        {
            case null:
                return;
            case ProjectNodeVm project:
                project.IsExpanded = !project.IsExpanded;
                return;
            case NewItemNodeVm:
                _ = NewItemCommand.ExecuteAsync(node);
                return;
            default:
                RequestContentFocus(TargetOf(node));
                if (!ReferenceEquals(SelectedNode, node))
                {
                    SelectNode(node);
                }
                else
                {
                    _ = NavigateAsync(node, node); // e.g. back from the settings page
                }

                return;
        }
    }

    [RelayCommand]
    private void OpenFolder(TreeNodeViewModel? node) => Run("Open folder", () =>
    {
        if (node is ItemNodeVm item && item.FilePath.Length > 0)
        {
            ShellLauncher.RevealInExplorer(item.FilePath);
        }
        else if (node is not null)
        {
            ShellLauncher.OpenFolder(node.FolderPath);
        }
    });

    // The tree's single template binds these with every node kind as parameter (the entries are hidden
    // for the other kinds), so they take the base type and check.

    /// <summary>The status-bar link: which item files could not be read and why; offers to open the first one in an editor.</summary>
    [RelayCommand]
    private Task ShowUnreadable() => RunAsync("Show unreadable files", async () =>
    {
        if (_repository is null || _repository.Store.UnreadableFiles is not { Count: > 0 } files)
        {
            UpdateStatus();
            return;
        }

        string root = _repository.Store.RootPath;
        string details = string.Join("\n\n", files.Select(f => $"{Path.GetRelativePath(root, f.Path)}\n{f.Reason}"));
        string message = $"These item files could not be read. A new file is left out until it is fixed; an item whose file broke while it was open keeps its last good version:\n\n{details}\n\n"
            + "Fix the front matter (between the --- lines) at the line named; the list picks the file up as soon as it is saved.";
        if (await _dialogs.ConfirmAsync(Plural(files.Count, "file") + " could not be read", message, primaryText: "Open in editor", closeText: "Close"))
        {
            ShellLauncher.OpenTextFile(files[0].Path);
        }
    });

    [RelayCommand]
    private void OpenFile(TreeNodeViewModel? target) => Run("Open file", () =>
    {
        if (target is ItemNodeVm node && node.FilePath.Length > 0)
        {
            ShellLauncher.OpenFile(node.FilePath);
        }
    });

    [RelayCommand]
    private void CopyLink(TreeNodeViewModel? target) => Run("Copy link", () =>
    {
        if (target is ItemNodeVm node)
        {
            ShellLauncher.CopyText(node.Link);
            ShowMessage(InfoBarSeverity.Success, "Link copied", node.Link);
        }
    });

    /// <summary>Context menu "Move to ▸": same path as a drop on the list node (confirmations, undo).</summary>
    [RelayCommand]
    private Task MoveItem(MoveItemRequest? request) =>
        request is null || ReferenceEquals(request.Item.List, request.Target)
            ? Task.CompletedTask
            : DropItemsAsync([request.Item.Model], request.Target.Model);

    [RelayCommand]
    private Task Refresh() => RunAsync("Refresh", async () =>
    {
        if (!_workspace.IsOpen)
        {
            await OpenWorkspaceAsync(_settings.Current.DataPath);
            return;
        }

        IsLoading = true;
        try
        {
            await _workspace.RefreshAsync();
        }
        finally
        {
            IsLoading = false;
        }
    });

    [RelayCommand]
    private Task OpenSettings() => RunAsync("Open settings", async () =>
    {
        if (await _navigation.ConfirmLeaveAsync())
        {
            _navigation.NavigateToSettings();
        }
    });

    /// <summary>Called by the item editor so the window caption can show the open item and its dirty state.</summary>
    public void SetEditorState(string? itemTitle, bool dirty)
    {
        if (itemTitle is null)
        {
            WindowTitle = AppTitle;
            return;
        }

        string title = itemTitle.Length == 0 ? "Untitled" : itemTitle;
        WindowTitle = $"{title}{(dirty ? "*" : "")} — {AppTitle}";
    }

    [RelayCommand]
    private Task GoHome() => RunAsync("Go home", async () =>
    {
        if (SelectedNode is not null)
        {
            SelectedNode = null; // navigates (after the leave check)
        }
        else if (await _navigation.ConfirmLeaveAsync())
        {
            _navigation.NavigateHome();
        }
    });

    private static ListNodeVm? ListOf(TreeNodeViewModel? node) => node switch
    {
        ListNodeVm list => list,
        FolderNodeVm folder => folder.List,
        ItemNodeVm item => item.List,
        NewItemNodeVm placeholder => placeholder.List,
        ProjectNodeVm project => project.Children.OfType<ListNodeVm>().FirstOrDefault(),
        _ => null,
    };

    private static string? ValidateName(string text, Func<string, string?> checkFolder)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Enter a name.";
        }

        return checkFolder(SlugHelper.ToFolderName(text));
    }

    private IOrganizerRepository RequireRepository() =>
        _repository ?? throw new InvalidOperationException("No data folder is open.");

    private async Task RunAsync(string action, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed", action);
            ShowMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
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
            ShowMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
        }
    }
}
