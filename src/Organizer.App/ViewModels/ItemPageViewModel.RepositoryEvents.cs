using Microsoft.Extensions.Logging;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// Keeping the page in step with repository changes: the item edited elsewhere, moved,
/// deleted or reloaded from disk.
/// </summary>
public sealed partial class ItemPageViewModel
{
    // ----- repository events --------------------------------------------------------------------

    private void OnRepositoryChanged(object? sender, RepositoryChangedEventArgs e) => _dispatcher.Post(() =>
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            ApplyChange(e);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Applying repository change {Change} to the editor failed", e);
        }
    });

    private void ApplyChange(RepositoryChangedEventArgs e)
    {
        switch (e.Kind)
        {
            case ChangeKind.Reset:
                ResolveAfterReload();
                return;

            case ChangeKind.StructureChanged:
                if (ConcernsMyList(e.Project, e.List))
                {
                    ResolveAfterReload();
                }

                return;

            case ChangeKind.ProjectRenamed when ReferenceEquals(e.Project, CurrentList?.Project):
            case ChangeKind.ListRenamed when ReferenceEquals(e.List, CurrentList):
            case ChangeKind.ListMoved when ReferenceEquals(e.List, CurrentList):
            case ChangeKind.FolderRenamed or ChangeKind.FolderMoved when Model.Folder is { } mine && e.Folder is { } renamed && mine.IsOrIsUnder(renamed):
                RefreshInfo(); // the breadcrumb and file path changed
                return;

            case ChangeKind.ListRemoved when IsDraft && ReferenceEquals(e.List, _draftList):
            case ChangeKind.ProjectRemoved when IsDraft && ReferenceEquals(e.Project, _draftList?.Project):
                MarkDeleted($"The list this {Noun} was going to be created in is gone. The editor is read-only.");
                return;

            case ChangeKind.ItemChanged when ReferenceEquals(e.Item, Model):
                if (e.IsDerived)
                {
                    FollowDerivedDone(); // the milestone followed its tasks; nothing the user could have typed changed
                }
                else if (!_saving)
                {
                    // Changed in-app but not by this editor (tree rename, list page, MCP).
                    OnChangedElsewhere(null, "This item was changed outside the editor.");
                }

                return;

            case ChangeKind.ItemChanged when e.PreviousItem is not null && ReferenceEquals(e.PreviousItem, Model):
                OnChangedElsewhere(e.Item, "This item was changed on disk.");
                return;

            case ChangeKind.ItemRemoved when ReferenceEquals(e.Item, Model):
                MarkDeleted(e.IsExternal ? "This item was deleted on disk. The editor is read-only." : "This item was deleted. The editor is read-only.");
                return;

            case ChangeKind.ItemMoved when ReferenceEquals(e.PreviousItem, Model):
                MarkDeleted($"This item was moved to '{e.List}'. The editor is read-only.");
                return;

            case ChangeKind.ItemAdded when IsDeleted && e.Item is not null && SamePlace(e.Item):
                // The file came back (undo of a delete in Explorer, for instance).
                IsDeleted = false;
                Rebind(e.Item);
                _owner.SelectPath($"{_projectName}/{_listName}/{Model.Id}");
                FocusEditor();
                return;
        }

        if ((ReferenceEquals(e.List, CurrentList) || ReferenceEquals(e.PreviousList, CurrentList)) && CurrentList is not null
            && e.Kind is ChangeKind.ItemAdded or ChangeKind.ItemChanged or ChangeKind.ItemRemoved or ChangeKind.ItemMoved)
        {
            RefreshParentOptions();
            RefreshDoneState(); // a task may have joined or left this milestone
            RefreshMilestoneTasks();
        }
    }

    private bool ConcernsMyList(Project? project, ItemList? list) => list is null
        ? project is not null && project.Name.Equals(_projectName, StringComparison.OrdinalIgnoreCase)
        : PathGuard.PathComparer.Equals(list.Path, _listPath);

    private bool SamePlace(Item other) =>
        other.Id == Model.Id && other.List is not null && PathGuard.PathComparer.Equals(other.List.Path, _listPath);

    /// <summary>True for the edited instance itself or a reloaded instance of the same item (same list folder and id).</summary>
    public bool IsSameItem(Item other) => ReferenceEquals(other, Model) || SamePlace(other);

    /// <summary>Whether two instances of the item carry the same data (a full reload replaces instances even when nothing changed).</summary>
    private static bool SameContent(Item a, Item b)
    {
        if (a.Title != b.Title || a.Body != b.Body || a.Updated != b.Updated || !a.Tags.SequenceEqual(b.Tags, StringComparer.Ordinal))
        {
            return false;
        }

        return (a, b) switch
        {
            (Issue x, Issue y) => x.Status == y.Status && x.Priority == y.Priority && x.Labels.SequenceEqual(y.Labels, StringComparer.Ordinal),
            (TaskItem x, TaskItem y) => x.Done == y.Done && x.Due == y.Due && x.Priority == y.Priority && x.IsMilestone == y.IsMilestone && x.ParentId == y.ParentId,
            (Note, Note) => ReferenceEquals(a.Folder, b.Folder),
            _ => false,
        };
    }

    /// <summary>After a Reset / StructureChanged: find out whether "our" item still exists, was replaced, or is gone.</summary>
    private void ResolveAfterReload()
    {
        if (_repository is null)
        {
            return;
        }

        Project? project = _repository.FindProject(_projectName);
        ItemList? list = project is null ? null : _repository.FindList(project, _listName);
        if (IsDraft)
        {
            // Nothing of the draft is on disk; it only needs its list to still exist (possibly a reloaded instance).
            if (list is null)
            {
                MarkDeleted($"The list this {Noun} was going to be created in is gone. The editor is read-only.");
            }
            else
            {
                _draftList = list;
                IsDeleted = false;
                RefreshInfo();
                RefreshParentOptions();
            }

            return;
        }

        Item? current = list is null ? null : _repository.FindItem(list, Model.Id);
        if (current is null)
        {
            MarkDeleted("This item is no longer in the data folder. The editor is read-only.");
        }
        else if (ReferenceEquals(current, Model))
        {
            if (IsDeleted)
            {
                IsDeleted = false;
            }

            RefreshInfo();
            RefreshParentOptions();
            RefreshDoneState();
            RefreshMilestoneTasks(); // the reload may have swapped or changed the milestone's tasks
        }
        else
        {
            IsDeleted = false;
            OnChangedElsewhere(current, "This item was changed on disk.");
        }
    }

    private void OnChangedElsewhere(Item? replacement, string message)
    {
        if (replacement is not null && SameContent(Model, replacement))
        {
            // Only the instance changed (full reload); keep the editor's state and follow the new one.
            Model = replacement;
            RefreshInfo();
            RefreshParentOptions();
            IsDirty = ComputeDirty();
            return;
        }

        if (!IsDirty)
        {
            if (replacement is not null)
            {
                Rebind(replacement);
            }
            else
            {
                LoadFromModel();
            }

            return;
        }

        _replacement = replacement;
        ExternalChangeText = message;
        HasExternalChange = true;
        CancelAutosave();
    }

    private void MarkDeleted(string message)
    {
        CancelAutosave();
        HasExternalChange = false;
        _replacement = null;
        DeletedText = message;
        IsDeleted = true;
    }

    /// <summary>Points the editor at a reloaded instance of the same item and shows its content.</summary>
    private void Rebind(Item replacement)
    {
        Model = replacement;
        HasExternalChange = false;
        _replacement = null;
        LoadFromModel();
    }

    private void RefreshParentOptions()
    {
        if (!ShowsParentPicker)
        {
            return;
        }

        _loading = true;
        try
        {
            RebuildParentOptions(Parent?.Id);
        }
        finally
        {
            _loading = false;
        }
    }
}
