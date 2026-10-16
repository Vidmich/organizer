using Organizer.App.Services;
using Organizer.Core.Model;

namespace Organizer.App.ViewModels;

/// <summary>
/// "Archived Projects" at the bottom of the tree: collapsed by default, its children are the
/// archived projects (most recently archived first). Selecting it shows the list of them with
/// their archive times and Unarchive buttons.
/// </summary>
public sealed class ArchivedProjectsNodeVm : TreeNodeViewModel
{
    /// <summary>The node's tree path (persisted with the expansion and selection); a colon cannot occur in a project's name.</summary>
    public const string NodePath = ":archived";

    public ArchivedProjectsNodeVm(MainViewModel owner)
        : base(owner, parent: null)
    {
        Refresh();
    }

    public override TreeNodeKind Kind => TreeNodeKind.Archive;

    public override string Path => NodePath;

    public override string FolderPath => "";

    public override string Tooltip => Children.Count switch
    {
        0 => "No archived projects",
        1 => "1 archived project: not loaded, hidden from search and MCP",
        int n => $"{n} archived projects: not loaded, hidden from search and MCP",
    };

    public override bool CanRename => false;

    public override bool CanDelete => false;

    public override bool CanDrag => false;

    protected override bool ComputeDefaultExpanded() => false;

    public override void Refresh()
    {
        Name = "Archived Projects";
        Glyph = TreeGlyphs.Archive;
        base.Refresh();
    }

    /// <summary>Brings the children in step with <paramref name="projects"/>; the nodes of projects that are still archived are kept (and so is a selection on them).</summary>
    public void Rebuild(IReadOnlyList<ArchivedProject> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);
        var old = new Dictionary<string, ArchivedProjectNodeVm>(StringComparer.OrdinalIgnoreCase);
        foreach (ArchivedProjectNodeVm node in Children.OfType<ArchivedProjectNodeVm>())
        {
            old.TryAdd(node.Model.Name, node);
        }

        var desired = new List<TreeNodeViewModel>(projects.Count);
        foreach (ArchivedProject project in projects)
        {
            if (old.Remove(project.Name, out ArchivedProjectNodeVm? node))
            {
                node.Model = project;
            }
            else
            {
                node = new ArchivedProjectNodeVm(Owner, this, project);
            }

            desired.Add(node);
        }

        CollectionSync.Reconcile(Children, desired, useMove: false);
        Refresh();
    }

    public ArchivedProjectNodeVm? Find(string name) =>
        Children.OfType<ArchivedProjectNodeVm>().FirstOrDefault(n => n.Model.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>An archived project in the tree: no children (it is not loaded); its page offers Unarchive.</summary>
public sealed class ArchivedProjectNodeVm : TreeNodeViewModel
{
    private ArchivedProject _model;

    public ArchivedProjectNodeVm(MainViewModel owner, ArchivedProjectsNodeVm parent, ArchivedProject model)
        : base(owner, parent)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        Refresh();
    }

    public ArchivedProject Model
    {
        get => _model;
        set
        {
            _model = value ?? throw new ArgumentNullException(nameof(value));
            Refresh();
        }
    }

    public override TreeNodeKind Kind => TreeNodeKind.ArchivedProject;

    public override string Path => $"{ArchivedProjectsNodeVm.NodePath}/{Model.Name}";

    public override string FolderPath => Model.Path;

    public override string Tooltip => $"Archived {ListOptions.Exact(Model.ArchivedAt)}\n{Model.Path}";

    public override bool CanRename => false;

    public override bool CanDelete => false;

    public override bool CanDrag => false;

    public override void Refresh()
    {
        Name = Model.Name;
        Glyph = TreeGlyphs.Project;
        base.Refresh();
    }
}
