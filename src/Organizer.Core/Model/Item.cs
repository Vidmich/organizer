namespace Organizer.Core.Model;

/// <summary>Base class for everything stored as an individual <c>NNNN-slug.md</c> file.</summary>
public abstract class Item
{
    /// <summary>Sequential id, unique within its list. Authoritative value lives in front matter.</summary>
    public int Id { get; set; }

    public string Title { get; set; } = "";

    /// <summary>URL/file-safe form of <see cref="Title"/>.</summary>
    public string Slug => SlugHelper.ToSlug(Title);

    /// <summary>Canonical file name for this item: <c>0012-crash-on-start.md</c>.</summary>
    public string FileName => SlugHelper.ToItemFileName(Id, Title);

    /// <summary>Markdown body (everything after the front matter). Uses <c>\n</c> line endings.</summary>
    public string Body { get; set; } = "";

    public DateTimeOffset Created { get; set; }

    public DateTimeOffset Updated { get; set; }

    /// <summary>Manual sort position within the list. Lower comes first; ties broken by <see cref="Id"/>.</summary>
    public int Order { get; set; }

    /// <summary>
    /// Id of the item this one is nested under, within the same list: the milestone of a task.
    /// Issues and notes do not nest (notes sit in folders, see <see cref="Folder"/>). A parent that
    /// does not exist, cannot hold items or would close a cycle counts as "no parent" (see
    /// <see cref="ItemTree.ParentOf"/>).
    /// </summary>
    public int? ParentId { get; set; }

    /// <summary>
    /// The sub-folder of the list the file sits in, or null at the top level of the list. Only
    /// notes lists have folders (<see cref="NoteFolder"/>); the store moves the file when it changes.
    /// </summary>
    public NoteFolder? Folder { get; set; }

    /// <summary>True when other items of the list can be nested under this one (a milestone).</summary>
    public virtual bool CanHoldItems => false;

    /// <summary>True when this item can be nested under another one (a task that is not a milestone).</summary>
    public virtual bool CanBeNested => false;

    /// <summary>
    /// True when the item is put away: it stays in its list (and file) but the tree does not show
    /// it and the list page only shows it on request. Issues with status archived.
    /// </summary>
    public virtual bool IsArchived => false;

    public IList<string> Tags { get; set; } = new List<string>();

    /// <summary>Absolute path of the backing file; empty until persisted.</summary>
    public string FilePath { get; set; } = "";

    /// <summary>The list this item belongs to; null while detached (not yet created, or deleted).</summary>
    public ItemList? List { get; set; }

    /// <summary>Line ending style of the backing file, preserved on save. <c>\n</c> for new items.</summary>
    public string LineEnding { get; set; } = "\n";

    /// <summary>Front-matter keys this app doesn't understand. Preserved verbatim on save.</summary>
    public IDictionary<string, object?> ExtraFields { get; } = new OrderedDictionary<string, object?>(StringComparer.Ordinal);

    public abstract ListType ListType { get; }

    /// <summary>Creates an empty item of the right subclass for a list type.</summary>
    public static Item CreateFor(ListType type) => type switch
    {
        ListType.Issues => new Issue(),
        ListType.Tasks => new TaskItem(),
        ListType.Notes => new Note(),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    public override string ToString() => $"#{Id} {Title}";
}

/// <summary>Bug / issue with a workflow status.</summary>
public sealed class Issue : Item
{
    /// <summary>A new issue starts <see cref="IssueStatus.Planned"/>; a file without a status reads as <see cref="IssueStatus.Open"/> (see <see cref="Markdown.ItemMapper"/>).</summary>
    public IssueStatus Status { get; set; } = IssueStatus.Planned;

    public Priority Priority { get; set; } = Priority.Medium;

    public IList<string> Labels { get; set; } = new List<string>();

    /// <summary>Resolved, closed or archived: no longer open.</summary>
    public bool IsClosed => Status is IssueStatus.Resolved or IssueStatus.Closed or IssueStatus.Archived;

    public override bool IsArchived => Status == IssueStatus.Archived;

    public override ListType ListType => ListType.Issues;
}

/// <summary>Task or milestone. A milestone is a task that groups other tasks via <see cref="ParentId"/>.</summary>
public sealed class TaskItem : Item
{
    public bool Done { get; set; }

    public DateOnly? Due { get; set; }

    public Priority Priority { get; set; } = Priority.Medium;

    public bool IsMilestone { get; set; }

    /// <summary>True when the task is not done and its due date lies before <paramref name="today"/>.</summary>
    public bool IsOverdue(DateOnly today) => !Done && Due is { } due && due < today;

    public override bool CanHoldItems => IsMilestone;

    public override bool CanBeNested => !IsMilestone;

    public override ListType ListType => ListType.Tasks;
}

/// <summary>Free-form note: a leaf. Notes are arranged in folders (<see cref="Item.Folder"/>), not under each other.</summary>
public sealed class Note : Item
{
    public override ListType ListType => ListType.Notes;
}
