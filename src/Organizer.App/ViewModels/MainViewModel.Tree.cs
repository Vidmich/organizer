using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.Core.Model;
using Organizer.Core.Settings;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// Building the navigation tree from the repository and keeping it in step with
/// repository change events (nodes added, refreshed, re-parented, removed; expansion state).
/// </summary>
public sealed partial class MainViewModel
{
    // ----- tree building ------------------------------------------------------------------------

    private void RebuildTree()
    {
        TreeExpansion expansion = _pendingExpansion ?? CurrentExpansion();
        string? selectedPath = _pendingSelection ?? SelectedNode?.Path;
        _pendingExpansion = null;
        _pendingSelection = null;

        // Replacing the nodes makes the TreeView drop its selection; that must not navigate away
        // (the page may show an item with unsaved changes), the reselection below decides.
        bool loaded = _repository is not null;
        _suspendPersist = true;
        _suppressNavigation = true;
        try
        {
            Nodes.Clear();
            if (loaded)
            {
                foreach (Project project in _repository!.Projects)
                {
                    var node = new ProjectNodeVm(this, project);
                    node.Rebuild();
                    Nodes.Add(node);
                }

                _archive = new ArchivedProjectsNodeVm(this);
                _archive.Rebuild(_repository.ArchivedProjects);
                Nodes.Add(_archive);
                ApplyExpansion(expansion);
            }
            else
            {
                _archive = null;
                SelectedNode = null;
            }

            UpdateStatus();
        }
        finally
        {
            _suspendPersist = false;
            _suppressNavigation = false;
        }

        if (loaded)
        {
            ReselectQuietly(selectedPath is null ? null : FindNode(selectedPath));
            _ = ReapplyExpansionAsync(expansion);
        }
        else
        {
            _ = NavigateAsync(null, null);
        }
    }

    /// <summary>
    /// The TreeView recycles its containers, and a recycled container pushes its collapsed state
    /// into the new node through the two-way binding. Expand the nodes again once the containers
    /// exist (as <paramref name="expansion"/> says), then make sure the selection is shown.
    /// </summary>
    private async Task ReapplyExpansionAsync(TreeExpansion expansion)
    {
        await Task.Delay(150);
        _suspendPersist = true;
        try
        {
            ApplyExpansion(expansion);
        }
        finally
        {
            _suspendPersist = false;
        }

        if (SelectedNode is not null)
        {
            SelectionRequested?.Invoke(this, SelectedNode);
        }
    }

    /// <summary>Sets every project, list, milestone and folder node to what <paramref name="expansion"/> says (its default when nothing was recorded).</summary>
    private void ApplyExpansion(TreeExpansion expansion)
    {
        if (_archive is not null)
        {
            Expand(_archive);
        }

        foreach (ProjectNodeVm project in Nodes.OfType<ProjectNodeVm>())
        {
            Expand(project);
            foreach (ListNodeVm list in project.Children.OfType<ListNodeVm>())
            {
                Expand(list);
                foreach (TreeNodeViewModel container in list.Containers.ToList())
                {
                    Expand(container);
                }
            }
        }

        void Expand(TreeNodeViewModel node)
        {
            bool expanded = expansion.For(node);
            if (node.IsExpanded != expanded)
            {
                node.IsExpanded = expanded;
            }
        }
    }

    private void RebuildProject(Project project)
    {
        ProjectNodeVm? node = FindProjectNode(project);
        if (node is null)
        {
            EnsureProjectNode(project);
            return;
        }

        (string? selectedPath, bool concerned) = SelectionUnder(node);
        TreeExpansion expansion = CurrentExpansion();
        _suspendPersist = true;
        _suppressNavigation = true;
        try
        {
            node.Refresh();
            node.Rebuild();
            Resort(Nodes, node, TreeOrder.Projects);
        }
        finally
        {
            _suspendPersist = false;
            _suppressNavigation = false;
        }

        ReselectAfterRebuild(selectedPath, concerned);
        _ = ReapplyExpansionAsync(expansion);
    }

    private void RebuildList(ItemList list)
    {
        ListNodeVm? node = FindListNode(list);
        if (node is null)
        {
            EnsureListNode(list);
            return;
        }

        (string? selectedPath, bool concerned) = SelectionUnder(node);
        TreeExpansion expansion = CurrentExpansion();
        _suspendPersist = true;
        _suppressNavigation = true;
        try
        {
            node.Refresh();
            node.Rebuild();
            Resort(node.Project.Children, node, TreeOrder.Lists);
        }
        finally
        {
            _suspendPersist = false;
            _suppressNavigation = false;
        }

        ReselectAfterRebuild(selectedPath, concerned);
        _ = ReapplyExpansionAsync(expansion);
    }

    /// <summary>The selected node's path and whether it is <paramref name="node"/> or one of its descendants.</summary>
    private (string? Path, bool Concerned) SelectionUnder(TreeNodeViewModel node) =>
        (SelectedNode?.Path, SelectedNode is not null && (ReferenceEquals(SelectedNode, node) || node.IsAncestorOf(SelectedNode)));

    /// <summary>After a subtree was rebuilt the selected node instance may be gone; re-resolve it by path.</summary>
    private void ReselectAfterRebuild(string? selectedPath, bool concerned)
    {
        if (concerned && selectedPath is not null)
        {
            ReselectQuietly(FindNode(selectedPath));
        }
    }

    /// <summary>
    /// Selects the node that replaces the previous selection after a rebuild. The page is only
    /// re-navigated when it does not already show the node's model; when the node is gone, an open
    /// item editor stays (it shows its own "deleted" state), only a list page falls back to the start page.
    /// </summary>
    private void ReselectQuietly(TreeNodeViewModel? node)
    {
        _suppressNavigation = true;
        try
        {
            SelectNode(node);
        }
        finally
        {
            _suppressNavigation = false;
        }

        if (node is not null)
        {
            _ = NavigateAsync(null, node);
        }
        else if (_navigation.CurrentTarget is ItemList)
        {
            _ = NavigateAsync(null, null);
        }
    }

    private ProjectNodeVm EnsureProjectNode(Project project)
    {
        ProjectNodeVm? node = FindProjectNode(project);
        if (node is null)
        {
            node = new ProjectNodeVm(this, project);
            node.Rebuild();
            InsertSorted(Nodes, node, TreeOrder.Projects);
            _ = SettleExpansionAsync(node, expanded: true);
        }

        return node;
    }

    /// <summary>
    /// Sets the expansion of a node that was just inserted. New project and list nodes start open
    /// (see <see cref="AppSettings.CollapsedPaths"/>), but setting that once is not enough: the
    /// container the TreeView realizes afterwards pushes its own (collapsed) state through the
    /// two-way binding, so the value is applied again once that has happened.
    /// </summary>
    private static async Task SettleExpansionAsync(TreeNodeViewModel node, bool expanded)
    {
        node.IsExpanded = expanded;
        await Task.Delay(150);
        node.IsExpanded = expanded;
    }

    /// <summary>Finds the node of <paramref name="list"/>, creating it (open unless <paramref name="expanded"/> says otherwise) when it is missing.</summary>
    private ListNodeVm? EnsureListNode(ItemList list, bool expanded = true)
    {
        ProjectNodeVm? project = FindProjectNode(list.Project);
        if (project is null)
        {
            return null;
        }

        ListNodeVm? node = project.FindList(list);
        if (node is null)
        {
            node = new ListNodeVm(this, project, list);
            node.Rebuild();
            InsertSorted(project.Children, node, TreeOrder.Lists);
            _ = SettleExpansionAsync(node, expanded);
        }

        return node;
    }

    private ItemNodeVm? EnsureItemNode(ItemList list, Item item)
    {
        ListNodeVm? listNode = EnsureListNode(list);
        if (listNode is null)
        {
            return null;
        }

        ItemNodeVm? node = listNode.FindItem(item);
        if (item.IsArchived)
        {
            // Archived issues stay out of the tree. One that was just archived from its own page
            // loses its node but keeps its page (RemoveNode leaves the page alone when it shows the item).
            RemoveNode(node, keepPage: true);
            return null;
        }

        TreeNodeViewModel parent = listNode.ParentFor(item);
        if (node is null)
        {
            node = new ItemNodeVm(this, listNode, parent, item);
            InsertSorted(parent.Children, node, TreeOrder.Items);
            ShowNewChild(parent);
            if (SelectedNode is null && _navigation.IsCurrent(item))
            {
                SelectNodeQuietly(node); // un-archived from its own page: the node is back, point the tree at it again
            }
        }
        else
        {
            if (!ReferenceEquals(node.Model, item))
            {
                node.Model = item;
            }
            else
            {
                node.Refresh();
            }

            if (ReferenceEquals(node.Parent, parent))
            {
                Resort(parent.Children, node, TreeOrder.Items);
            }
            else
            {
                Reparent(node, parent); // the item was moved to another milestone / note (or to the top level)
            }
        }

        // A container adopts the items already pointing at it (an item saved before its parent
        // arrived, or a task that just became a milestone); a node that stopped being a container
        // lets its children go where their links say (the list level).
        if (node.CanHoldItems)
        {
            foreach (ItemNodeVm child in listNode.Items.Where(i => !ReferenceEquals(i.Parent, node) && ReferenceEquals(listNode.ParentFor(i.Model), node)).ToList())
            {
                Reparent(child, node);
            }
        }
        else if (node.Children.Count > 0)
        {
            foreach (ItemNodeVm child in node.Children.OfType<ItemNodeVm>().ToList())
            {
                Reparent(child, listNode.ParentFor(child.Model));
            }
        }

        listNode.Refresh();
        return node;
    }

    /// <summary>Adds or updates the node of a folder (and, recursively, of the folders below it); moves it when its parent changed.</summary>
    private FolderNodeVm? EnsureFolderNode(ItemList list, NoteFolder folder)
    {
        ListNodeVm? listNode = EnsureListNode(list);
        if (listNode is null)
        {
            return null;
        }

        FolderNodeVm? node = listNode.FindFolder(folder);
        TreeNodeViewModel parent = listNode.ParentFor(folder);
        if (node is null)
        {
            node = new FolderNodeVm(this, listNode, parent, folder);
            InsertSorted(parent.Children, node, TreeOrder.Items);
            ShowNewChild(parent);
        }
        else
        {
            node.Refresh();
            if (ReferenceEquals(node.Parent, parent))
            {
                Resort(parent.Children, node, TreeOrder.Items);
            }
            else
            {
                Reparent(node, parent);
            }
        }

        foreach (NoteFolder child in folder.Folders)
        {
            EnsureFolderNode(list, child);
        }

        RefreshSubtree(node); // paths of the notes and folders below changed with a rename / move
        listNode.Refresh();
        return node;
    }

    /// <summary>
    /// Moves <paramref name="node"/> under <paramref name="parent"/> (a milestone, a folder or the
    /// list) as remove + insert, keeping a selection on it or below it without navigating (as in
    /// <see cref="MoveSibling"/>).
    /// </summary>
    private void Reparent(TreeNodeViewModel node, TreeNodeViewModel parent)
    {
        TreeNodeViewModel? selected = SelectedNode;
        bool concerned = selected is not null && (ReferenceEquals(selected, node) || node.IsAncestorOf(selected));
        _suppressNavigation = true;
        try
        {
            node.Parent?.Children.Remove(node);
            node.Parent = parent;
            InsertSorted(parent.Children, node, TreeOrder.Items);
            ShowNewChild(parent);
            if (concerned)
            {
                SelectNode(selected);
            }
        }
        finally
        {
            _suppressNavigation = false;
        }
    }

    /// <summary>A milestone or folder that just received a node is opened so the node is visible; lists are left as they are.</summary>
    private static void ShowNewChild(TreeNodeViewModel parent)
    {
        if (parent is (ItemNodeVm or FolderNodeVm) and { IsExpanded: false })
        {
            _ = SettleExpansionAsync(parent, expanded: true);
        }
    }

    /// <summary>Sorts a list's items at every level (the list's children and each container's).</summary>
    private void SortItems(ListNodeVm list)
    {
        SortAll(list.Children, TreeOrder.Items);
        foreach (TreeNodeViewModel container in list.Containers.ToList())
        {
            SortAll(container.Children, TreeOrder.Items);
        }
    }

    /// <summary>
    /// Removes a node from the tree. When it (or an ancestor) is selected the selection is cleared;
    /// with <paramref name="keepPage"/> the open item editor stays on screen in its read-only
    /// "deleted" state instead of falling back to the start page (external deletes, task 04).
    /// </summary>
    private void RemoveNode(TreeNodeViewModel? node, bool keepPage = false)
    {
        if (node is null)
        {
            return;
        }

        if (node is ItemNodeVm { Children.Count: > 0 } container)
        {
            // Deleting a milestone leaves its tasks in the list, unscheduled (their parent link now
            // points nowhere, see ItemTree.ParentOf). A deleted folder takes its contents with it.
            foreach (TreeNodeViewModel child in container.Children.ToList())
            {
                Reparent(child, container.List);
            }
        }

        if (SelectedNode is not null && (ReferenceEquals(SelectedNode, node) || node.IsAncestorOf(SelectedNode)))
        {
            _suppressNavigation = keepPage && SelectedNode is ItemNodeVm item && _navigation.IsCurrent(item.Model);
            try
            {
                SelectedNode = null;
            }
            finally
            {
                _suppressNavigation = false;
            }
        }

        ObservableCollection<TreeNodeViewModel> siblings = node.Parent?.Children ?? Nodes;
        bool parentExpanded = node.Parent?.IsExpanded ?? false;
        siblings.Remove(node);
        node.Parent?.Refresh();
        if (parentExpanded && node.Parent is ListNodeVm { IsExpanded: false, Children.Count: > 0 } list)
        {
            // Removing the last item collapsed the list (the TreeView pushes that through the two-way
            // binding); Refresh() just put the "+ New item" placeholder in, so show it.
            list.IsExpanded = true;
        }
    }

    /// <summary>Brings "Archived Projects" in step with the repository, keeping a selection on a project that is still archived.</summary>
    private void RebuildArchive()
    {
        if (_archive is null || _repository is null)
        {
            return;
        }

        TreeNodeViewModel? selected = SelectedNode;
        _suppressNavigation = true;
        try
        {
            _archive.Rebuild(_repository.ArchivedProjects);
            if (selected is ArchivedProjectNodeVm && _archive.Children.Contains(selected))
            {
                SelectNode(selected); // the TreeView may have dropped it while the siblings changed
            }
        }
        finally
        {
            _suppressNavigation = false;
        }
    }

    private ProjectNodeVm? FindProjectNode(Project project) =>
        Nodes.OfType<ProjectNodeVm>().FirstOrDefault(n => ReferenceEquals(n.Model, project))
        ?? Nodes.OfType<ProjectNodeVm>().FirstOrDefault(n => n.Model.Name.Equals(project.Name, StringComparison.OrdinalIgnoreCase));

    private ListNodeVm? FindListNode(ItemList list) => FindProjectNode(list.Project)?.FindList(list);

    /// <summary>Resolves a tree path (<c>Project</c>, <c>Project/List</c>, <c>Project/List/12</c>, <c>Project/List/Recipes/Sweet</c> for a folder).</summary>
    public TreeNodeViewModel? FindNode(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (path.Equals(ArchivedProjectsNodeVm.NodePath, StringComparison.Ordinal))
        {
            return _archive;
        }

        if (path.StartsWith(ArchivedProjectsNodeVm.NodePath + "/", StringComparison.Ordinal))
        {
            return _archive?.Find(path[(ArchivedProjectsNodeVm.NodePath.Length + 1)..]);
        }

        string[] parts = path.Split('/', 3);
        ProjectNodeVm? project = Nodes.OfType<ProjectNodeVm>()
            .FirstOrDefault(n => n.Model.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (project is null || parts.Length == 1)
        {
            return project;
        }

        ListNodeVm? list = project.Children.OfType<ListNodeVm>()
            .FirstOrDefault(n => n.Model.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
        if (list is null || parts.Length == 2)
        {
            return list;
        }

        return int.TryParse(parts[2], out int id) ? list.FindItem(id) : list.FindFolder(parts[2]);
    }

    private static void InsertSorted(ObservableCollection<TreeNodeViewModel> siblings, TreeNodeViewModel node, Comparison<TreeNodeViewModel> order) =>
        TreeOrder.Insert(siblings, node, order);

    private void Resort(ObservableCollection<TreeNodeViewModel> siblings, TreeNodeViewModel node, Comparison<TreeNodeViewModel> order)
    {
        int oldIndex = siblings.IndexOf(node);
        if (oldIndex < 0)
        {
            return;
        }

        int newIndex = 0;
        for (int i = 0; i < siblings.Count; i++)
        {
            if (i != oldIndex && order(siblings[i], node) <= 0)
            {
                newIndex++;
            }
        }

        if (newIndex != oldIndex)
        {
            MoveSibling(siblings, oldIndex, newIndex);
        }
    }

    private void SortAll(ObservableCollection<TreeNodeViewModel> siblings, Comparison<TreeNodeViewModel> order)
    {
        var sorted = siblings.ToList();
        sorted.Sort(order);
        for (int target = 0; target < sorted.Count; target++)
        {
            // Everything before target is in place already, so the node is at target or after it:
            // searching from there keeps a nearly sorted list (one item moved) linear.
            int current = target;
            while (current < siblings.Count && !ReferenceEquals(siblings[current], sorted[target]))
            {
                current++;
            }

            if (current != target && current < siblings.Count)
            {
                MoveSibling(siblings, current, target);
            }
        }
    }

    /// <summary>
    /// Moves a node among its siblings as remove + insert: the TreeView ignores
    /// <see cref="ObservableCollection{T}.Move"/>, and the removal makes it drop the selection, so
    /// a selected node (or descendant) is re-selected without navigating.
    /// </summary>
    private void MoveSibling(ObservableCollection<TreeNodeViewModel> siblings, int from, int to)
    {
        TreeNodeViewModel node = siblings[from];
        TreeNodeViewModel? selected = SelectedNode;
        bool concerned = selected is not null && (ReferenceEquals(selected, node) || node.IsAncestorOf(selected));
        _suppressNavigation = true;
        try
        {
            siblings.RemoveAt(from);
            siblings.Insert(to, node);
            if (concerned)
            {
                SelectNode(selected);
            }
        }
        finally
        {
            _suppressNavigation = false;
        }
    }

    /// <summary>True while <paramref name="node"/> hangs off <see cref="Nodes"/> (it may have been removed by a rebuild).</summary>
    public bool IsAttached(TreeNodeViewModel node)
    {
        TreeNodeViewModel current = node;
        while (current.Parent is { } parent)
        {
            if (!parent.Children.Contains(current))
            {
                return false;
            }

            current = parent;
        }

        return Nodes.Contains(current);
    }

    // ----- repository events --------------------------------------------------------------------

    private void OnRepositoryChanged(object? sender, RepositoryChangedEventArgs e) => _dispatcher.Post(() =>
    {
        if (!ReferenceEquals(sender, _repository))
        {
            return;
        }

        try
        {
            ApplyChange(e);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Applying repository change {Change} to the tree failed", e);
            ShowMessage(InfoBarSeverity.Warning, "The tree may be out of date", "Press F5 to reload.");
        }
    });

    private void ApplyChange(RepositoryChangedEventArgs e)
    {
        switch (e.Kind)
        {
            case ChangeKind.Reset:
                ClearUndo();
                RebuildTree();
                if (e.IsExternal)
                {
                    ShowMessage(InfoBarSeverity.Informational, "Reloaded", "The data folder was reloaded after changes on disk.");
                }

                break;

            case ChangeKind.ProjectAdded:
                EnsureProjectNode(e.Project!);
                break;

            case ChangeKind.ProjectRenamed:
                if (FindProjectNode(e.Project!) is { } renamedProject)
                {
                    RefreshSubtree(renamedProject);
                    Resort(Nodes, renamedProject, TreeOrder.Projects);
                }

                break;

            case ChangeKind.ProjectRemoved:
                RemoveNode(FindProjectNode(e.Project!));
                break;

            case ChangeKind.ArchivedProjectsChanged:
                RebuildArchive();
                break;

            case ChangeKind.ListAdded:
                EnsureListNode(e.List!);
                break;

            case ChangeKind.ListRenamed:
                if (FindListNode(e.List!) is { } renamedList)
                {
                    RefreshSubtree(renamedList);
                    Resort(renamedList.Project.Children, renamedList, TreeOrder.Lists);
                }

                break;

            case ChangeKind.ListRemoved:
                RemoveNode(FindListNode(e.List!));
                break;

            case ChangeKind.ListMoved:
                RelocateListNode(e.List!, e.PreviousProject);
                break;

            case ChangeKind.ListsReordered:
                if (FindProjectNode(e.Project!) is { } reorderedProject)
                {
                    SortAll(reorderedProject.Children, TreeOrder.Lists);
                }

                break;

            case ChangeKind.ItemAdded:
            case ChangeKind.ItemChanged:
                if (e.PreviousItem is not null && !ReferenceEquals(e.PreviousItem, e.Item)
                    && FindListNode(e.List!)?.FindItem(e.PreviousItem) is { } replaced && !ReferenceEquals(replaced.Model, e.Item))
                {
                    // An external reload replaced the instance: re-point the existing node.
                    replaced.Model = e.Item!;
                }

                EnsureItemNode(e.List!, e.Item!);
                break;

            case ChangeKind.ItemRemoved:
                RemoveNode(FindListNode(e.List!)?.FindItem(e.Item!), keepPage: e.IsExternal);
                break;

            case ChangeKind.ItemMoved:
                bool wasSelected = SelectedNode is ItemNodeVm moved && ReferenceEquals(moved.Model, e.PreviousItem);
                if (e.PreviousList is not null && e.PreviousItem is not null)
                {
                    RemoveNode(FindListNode(e.PreviousList)?.FindItem(e.PreviousItem));
                }

                ItemNodeVm? target = EnsureItemNode(e.List!, e.Item!);
                if (wasSelected && target is not null)
                {
                    SelectNode(target);
                }

                break;

            case ChangeKind.ItemsReordered:
                if (FindListNode(e.List!) is { } reordered)
                {
                    SortItems(reordered);
                }

                break;

            case ChangeKind.FolderAdded:
            case ChangeKind.FolderRenamed:
            case ChangeKind.FolderMoved:
            case ChangeKind.FolderChanged:
                EnsureFolderNode(e.List!, e.Folder!);
                if (e.Kind is ChangeKind.FolderRenamed or ChangeKind.FolderMoved)
                {
                    SchedulePersistTreeState(); // the paths below the folder changed
                    if (_navigation.IsCurrent(e.Folder))
                    {
                        _navigation.Refresh();
                    }
                }

                break;

            case ChangeKind.FolderRemoved:
                RemoveNode(FindListNode(e.List!)?.FindFolder(e.Folder!));
                break;

            case ChangeKind.StructureChanged:
                if (e.List is null)
                {
                    RebuildProject(e.Project!);
                }
                else
                {
                    RebuildList(e.List);
                }

                if (e.IsExternal)
                {
                    ShowMessage(InfoBarSeverity.Informational, "Updated from disk", $"'{e.List?.Name ?? e.Project?.Name}' was reloaded after changes on disk.");
                }

                break;
        }

        UpdateStatus();
        if (e.Kind is ChangeKind.ProjectRenamed or ChangeKind.ListRenamed or ChangeKind.ListMoved)
        {
            SchedulePersistTreeState();
        }

        // List and item pages track the repository themselves (ListPageViewModel, ItemPageViewModel),
        // so no page is re-shown here.
    }

    /// <summary>
    /// A list moved to another project: its node is recreated under the new project node. The
    /// selection (list or one of its items) and the expansion follow; the page is not re-navigated
    /// because it still shows the same model instance.
    /// </summary>
    private void RelocateListNode(ItemList list, Project? previousProject)
    {
        ListNodeVm? old = previousProject is null ? null : FindProjectNode(previousProject)?.FindList(list);
        old ??= Nodes.OfType<ProjectNodeVm>().Select(p => p.FindList(list)).FirstOrDefault(n => n is not null);
        if (old is not null && ReferenceEquals(old.Project.Model, list.Project))
        {
            return; // already under the right project (rebuilt by a Reset in between)
        }

        int? selectedId = SelectedNode is ItemNodeVm { List: { } selectedList } item && ReferenceEquals(selectedList, old) ? item.Model.Id : null;
        bool listSelected = SelectedNode is not null && ReferenceEquals(SelectedNode, old);
        bool expanded = old?.IsExpanded ?? true;

        _suppressNavigation = true;
        _suspendPersist = true;
        try
        {
            RemoveNode(old);
            ListNodeVm? node = EnsureListNode(list, expanded);
            if (node is null)
            {
                return;
            }

            node.Project.IsExpanded = true;
            if (listSelected)
            {
                SelectNode(node);
            }
            else if (selectedId is { } id && node.FindItem(id) is { } itemNode)
            {
                SelectNode(itemNode);
            }
        }
        finally
        {
            _suppressNavigation = false;
            _suspendPersist = false;
        }
    }

    private static void RefreshSubtree(TreeNodeViewModel node)
    {
        node.Refresh();
        foreach (TreeNodeViewModel descendant in node.Descendants())
        {
            descendant.Refresh();
        }
    }

    private void UpdateStatus()
    {
        int projects = Nodes.OfType<ProjectNodeVm>().Count();
        int lists = 0;
        int items = 0;
        foreach (ProjectNodeVm project in Nodes.OfType<ProjectNodeVm>())
        {
            lists += project.Children.Count;
            foreach (ListNodeVm list in project.Children.OfType<ListNodeVm>())
            {
                items += list.ItemCount;
            }
        }

        StatusText = _repository is null ? "No data folder open" : $"{Plural(projects, "project")} · {Plural(lists, "list")} · {Plural(items, "item")}";
        UpdateUnreadable();
    }

    /// <summary>
    /// Item files the store had to leave out (see <see cref="IOrganizerStore.UnreadableFiles"/>):
    /// counted in the status bar, and announced with a warning when new ones turn up (on opening the
    /// data folder or after changes on disk). The status-bar link shows the details.
    /// </summary>
    private void UpdateUnreadable()
    {
        IReadOnlyList<UnreadableFile> files = _repository?.Store.UnreadableFiles ?? [];
        UnreadableText = files.Count == 0 ? "" : $"{Plural(files.Count, "file")} could not be read";
        int before = _announcedUnreadable.Count;
        _announcedUnreadable.IntersectWith(files.Select(f => f.Path)); // a file fixed and broken again is announced again
        bool shrank = _announcedUnreadable.Count < before;
        bool fresh = files.Count(f => _announcedUnreadable.Add(f.Path)) > 0;
        bool showing = _unreadableMessage is { } shown && Messages.Contains(shown);
        if (files.Count == 0 || fresh || (shrank && showing))
        {
            // One warning at a time: replaced when more files break (or fewer, while it is still
            // open: a closed warning is not brought back for good news), closed when all are fixed.
            if (_unreadableMessage is { } previous)
            {
                DismissMessage(previous);
                _unreadableMessage = null;
            }

            if (files.Count > 0)
            {
                string names = string.Join(", ", files.Take(3).Select(f => Path.GetFileName(f.Path))) + (files.Count > 3 ? ", ..." : "");
                _unreadableMessage = ShowMessage(
                    InfoBarSeverity.Warning,
                    files.Count == 1 ? "An item file could not be read" : $"{files.Count} item files could not be read",
                    $"{names}. Click \"{UnreadableText}\" in the status bar for details.");
            }
        }
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
