using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Organizer.App.Services;
using Organizer.Core.Model;
using Organizer.Core.Search;

namespace Organizer.App.ViewModels;

/// <summary>
/// One row of a list view. Mirrors an <see cref="Item"/>; inline edits (status, priority, done, ...)
/// write the model and ask the <see cref="Owner"/> to save it, while <see cref="Refresh"/> pulls
/// the model back into the row after external changes.
/// </summary>
public abstract partial class ItemRowVm : ObservableObject
{
    private bool _syncing;

    protected ItemRowVm(ListPageViewModel owner, Item model)
    {
        Owner = owner;
        Model = model;
    }

    public ListPageViewModel Owner { get; }

    /// <summary>The backing item. Replaced by <see cref="Attach"/> when an external reload swaps the instance.</summary>
    public Item Model { get; private set; }

    public int Id => Model.Id;

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial string IdText { get; set; } = "";

    [ObservableProperty]
    public partial string UpdatedText { get; set; } = "";

    [ObservableProperty]
    public partial string UpdatedTooltip { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<string> Tags { get; set; } = [];

    [ObservableProperty]
    public partial bool HasTags { get; set; }

    /// <summary>Tree path <c>Project/List/12</c>; used to open the item.</summary>
    public string Path => $"{Model.List?.Project.Name}/{Model.List?.Name}/{Model.Id}";

    public string FilePath => Model.FilePath;

    public string Link => Model.List is null
        ? $"organizer:///{Model.Id}"
        : $"organizer://{Uri.EscapeDataString(Model.List.Project.Name)}/{Uri.EscapeDataString(Model.List.Name)}/{Model.Id}";

    /// <summary>True while <see cref="Refresh"/> writes model values into the row (setters must not save).</summary>
    protected bool Syncing => _syncing;

    /// <summary>Points the row at a replacement instance of the same item and refreshes.</summary>
    public void Attach(Item model)
    {
        Model = model;
        Refresh();
    }

    /// <summary>Re-reads every displayed value from <see cref="Model"/>.</summary>
    public void Refresh()
    {
        _syncing = true;
        try
        {
            Title = Model.Title.Length > 0 ? Model.Title : $"#{Model.Id}";
            IdText = $"#{Model.Id}";
            UpdatedText = ListOptions.Relative(Model.Updated);
            UpdatedTooltip = $"Updated {ListOptions.Exact(Model.Updated)}\nCreated {ListOptions.Exact(Model.Created)}";
            Tags = Model.Tags.ToArray();
            HasTags = Tags.Count > 0;
            RefreshCore();
        }
        finally
        {
            _syncing = false;
        }
    }

    protected abstract void RefreshCore();

    /// <summary>Applies an inline edit to the model and saves it (unless the value came from <see cref="Refresh"/>).</summary>
    protected void Edit(Action<Item> apply, string what)
    {
        if (_syncing)
        {
            return;
        }

        apply(Model);
        _ = Owner.SaveRowAsync(this, what);
    }

    /// <summary>Whether the row passes the quick filter (same syntax as the global search: terms, <c>#id</c>, <c>label:</c>, <c>is:</c>, ...).</summary>
    public bool Matches(SearchMatcher filter) => filter.IsMatch(Model);

    public override string ToString() => $"#{Id} {Title}";
}

/// <summary>Row of an Issues list: inline status and priority.</summary>
public sealed partial class IssueRowVm : ItemRowVm
{
    public IssueRowVm(ListPageViewModel owner, Issue model)
        : base(owner, model)
    {
        Refresh();
    }

    public new Issue Model => (Issue)base.Model;

    [ObservableProperty]
    public partial StatusOption Status { get; set; } = ListOptions.Statuses[0];

    [ObservableProperty]
    public partial PriorityOption Priority { get; set; } = ListOptions.Priorities[1];

    [ObservableProperty]
    public partial bool IsClosed { get; set; }

    public IReadOnlyList<string> Labels => Model.Labels.ToArray();

    public bool HasLabels => Model.Labels.Count > 0;

    /// <summary>Labels or tags: whether a board card needs its chip row.</summary>
    public bool HasChips => HasLabels || Model.Tags.Count > 0;

    partial void OnStatusChanged(StatusOption oldValue, StatusOption newValue)
    {
        if (newValue is null)
        {
            // A ComboBox being torn down can push null through the two-way binding; keep the model value.
            Status = ListOptions.ForStatus(Model.Status);
            return;
        }

        if (oldValue is null || newValue.Value == Model.Status)
        {
            return;
        }

        Edit(i => ((Issue)i).Status = newValue.Value, "Change status");
        IsClosed = Model.IsClosed;
    }

    partial void OnPriorityChanged(PriorityOption oldValue, PriorityOption newValue)
    {
        if (newValue is null)
        {
            Priority = ListOptions.ForPriority(Model.Priority);
            return;
        }

        if (oldValue is null || newValue.Value == Model.Priority)
        {
            return;
        }

        Edit(i => ((Issue)i).Priority = newValue.Value, "Change priority");
    }

    protected override void RefreshCore()
    {
        Status = ListOptions.ForStatus(Model.Status);
        Priority = ListOptions.ForPriority(Model.Priority);
        IsClosed = Model.IsClosed;
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(HasLabels));
        OnPropertyChanged(nameof(HasChips));
    }
}

/// <summary>Row of a Tasks list: a task or a milestone (group header with progress).</summary>
public sealed partial class TaskRowVm : ItemRowVm
{
    public TaskRowVm(ListPageViewModel owner, TaskItem model)
        : base(owner, model)
    {
        Refresh();
    }

    public new TaskItem Model => (TaskItem)base.Model;

    [ObservableProperty]
    public partial bool Done { get; set; }

    [ObservableProperty]
    public partial bool IsMilestone { get; set; }

    [ObservableProperty]
    public partial string DueText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasDue { get; set; }

    [ObservableProperty]
    public partial bool IsOverdue { get; set; }

    [ObservableProperty]
    public partial PriorityOption Priority { get; set; } = ListOptions.Priorities[1];

    /// <summary>Left margin: child tasks sit under their milestone.</summary>
    [ObservableProperty]
    public partial Thickness Indent { get; set; }

    /// <summary>Milestone progress in percent (done/total of the child tasks).</summary>
    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string ProgressText { get; set; } = "";

    /// <summary>False for a milestone with tasks: its Done follows them (see <see cref="MilestoneState"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DoneToolTip))]
    public partial bool CanToggleDone { get; set; } = true;

    public string DoneToolTip => CanToggleDone ? "Done" : "Done when all of the milestone's tasks are done";

    public int? ParentId => Model.ParentId;

    /// <summary>Text for the "Set milestone" menus.</summary>
    public string MilestoneMenuText => Model.Title.Length > 0 ? Model.Title : $"#{Model.Id}";

    partial void OnDoneChanged(bool value)
    {
        if (Syncing || value == Model.Done)
        {
            return;
        }

        if (!CanToggleDone)
        {
            Done = Model.Done;
            return;
        }

        Edit(i => ((TaskItem)i).Done = value, value ? "Mark done" : "Mark not done");
        IsOverdue = ComputeOverdue();
    }

    partial void OnPriorityChanged(PriorityOption oldValue, PriorityOption newValue)
    {
        if (newValue is null)
        {
            Priority = ListOptions.ForPriority(Model.Priority);
            return;
        }

        if (oldValue is null || newValue.Value == Model.Priority)
        {
            return;
        }

        Edit(i => ((TaskItem)i).Priority = newValue.Value, "Change priority");
    }

    public void SetProgress(int done, int total)
    {
        Progress = total == 0 ? 0 : 100.0 * done / total;
        ProgressText = total == 0 ? "No tasks" : $"{done}/{total}";
        CanToggleDone = total == 0;
    }

    public void SetIndent(bool indented) => Indent = new Thickness(indented ? 28 : 0, 0, 0, 0);

    protected override void RefreshCore()
    {
        Done = Model.Done;
        IsMilestone = Model.IsMilestone;
        if (!IsMilestone)
        {
            CanToggleDone = true; // milestones are told by SetProgress
        }

        DueText = ListOptions.DueText(Model.Due);
        HasDue = Model.Due is not null;
        IsOverdue = ComputeOverdue();
        Priority = ListOptions.ForPriority(Model.Priority);
        OnPropertyChanged(nameof(ParentId));
        OnPropertyChanged(nameof(MilestoneMenuText));
    }

    private bool ComputeOverdue() => !Model.Done && Model.Due is { } due && due < DateOnly.FromDateTime(DateTime.Today);
}

/// <summary>Row of a Notes list: title, body preview and tags.</summary>
public sealed partial class NoteRowVm : ItemRowVm
{
    private const int PreviewLength = 120;

    public NoteRowVm(ListPageViewModel owner, Note model)
        : base(owner, model)
    {
        Refresh();
    }

    [ObservableProperty]
    public partial string Preview { get; set; } = "";

    [ObservableProperty]
    public partial bool HasPreview { get; set; }

    /// <summary>The note's folder inside the shown scope ("Recipes / Sweet"); set while the quick filter shows hits from sub-folders, empty otherwise.</summary>
    [ObservableProperty]
    public partial string LocationText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasLocation { get; set; }

    /// <summary>Text for menus and drop captions.</summary>
    public string MenuText => Model.Title.Length > 0 ? Model.Title : $"#{Model.Id}";

    /// <summary>Shows the note's folder relative to <paramref name="scope"/> (null = the list); nothing when the note sits directly in it.</summary>
    public void ShowLocation(NoteFolder? scope)
    {
        NoteFolder? folder = Model.Folder;
        if (folder is null || ReferenceEquals(folder, scope))
        {
            LocationText = "";
        }
        else
        {
            IEnumerable<NoteFolder> chain = folder.Ancestors().Reverse().Append(folder);
            if (scope is not null)
            {
                chain = chain.SkipWhile(f => !ReferenceEquals(f, scope)).Skip(1);
            }

            LocationText = string.Join(" / ", chain.Select(f => f.Name));
        }

        HasLocation = LocationText.Length > 0;
    }

    protected override void RefreshCore()
    {
        Preview = MakePreview(Model.Body, Model.Title);
        HasPreview = Preview.Length > 0;
        OnPropertyChanged(nameof(MenuText));
    }

    /// <summary>
    /// First <see cref="PreviewLength"/> characters of the body as plain text: a leading heading that
    /// repeats the title is dropped, markdown markers and links are stripped, whitespace collapsed.
    /// </summary>
    internal static string MakePreview(string body, string? title = null)
    {
        var sb = new System.Text.StringBuilder(PreviewLength + 1);
        bool pendingSpace = false;
        bool first = true;
        foreach (string rawLine in body.Split((char)10))
        {
            string line = rawLine.Trim();
            line = LineMarkers().Replace(line, "");
            line = Links().Replace(line, "$1");
            line = InlineMarkers().Replace(line, "");
            line = line.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (first && title is not null && string.Equals(line, title.Trim(), StringComparison.CurrentCultureIgnoreCase))
            {
                first = false;
                continue;
            }

            first = false;
            foreach (char c in line)
            {
                if (char.IsWhiteSpace(c))
                {
                    pendingSpace = sb.Length > 0;
                    continue;
                }

                if (pendingSpace)
                {
                    sb.Append(' ');
                    pendingSpace = false;
                }

                sb.Append(c);
                if (sb.Length >= PreviewLength)
                {
                    return sb.Append('…').ToString();
                }
            }

            pendingSpace = sb.Length > 0;
        }

        return sb.ToString();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(#{1,6}\s+|>\s*|[-*+]\s+|\d+[.)]\s+|\[[ xX]\]\s+)+")]
    private static partial System.Text.RegularExpressions.Regex LineMarkers();

    [System.Text.RegularExpressions.GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial System.Text.RegularExpressions.Regex Links();

    [System.Text.RegularExpressions.GeneratedRegex(@"[*_`~]+")]
    private static partial System.Text.RegularExpressions.Regex InlineMarkers();
}

/// <summary>Pseudo-row shown above tasks that belong to no milestone.</summary>
public sealed partial class TaskGroupHeaderVm : ObservableObject
{
    public string Title => "Unscheduled";

    [ObservableProperty]
    public partial string CountText { get; set; } = "";

    public void SetCounts(int done, int total) => CountText = total == 0 ? "" : $"{done}/{total} done";
}

/// <summary>Row of a Notes list or folder page for a sub-folder: name, description preview and contents count. Opens the folder's page.</summary>
public sealed partial class FolderRowVm : ObservableObject
{
    public FolderRowVm(ListPageViewModel owner, NoteFolder model)
    {
        Owner = owner;
        Model = model;
        Refresh();
    }

    public ListPageViewModel Owner { get; }

    public NoteFolder Model { get; }

    public string Glyph => TreeGlyphs.NoteFolder;

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    /// <summary>"3 notes · 1 folder" (direct contents).</summary>
    [ObservableProperty]
    public partial string CountText { get; set; } = "";

    [ObservableProperty]
    public partial string Preview { get; set; } = "";

    [ObservableProperty]
    public partial bool HasPreview { get; set; }

    /// <summary>Everything below the folder, for the delete prompt: "3 notes and 1 folder".</summary>
    public string ContentsText
    {
        get
        {
            int notes = Model.AllItems().Count();
            int folders = Model.Descendants().Count();
            string n = notes == 1 ? "1 note" : $"{notes} notes";
            return folders == 0 ? n : $"{n} and {(folders == 1 ? "1 folder" : $"{folders} folders")}";
        }
    }

    /// <summary>Tree path <c>Project/List/Recipes/Sweet</c>.</summary>
    public string Path => $"{Model.List.Project.Name}/{Model.List.Name}/{Model.RelativePath}";

    public string FolderPath => Model.Path;

    public void Refresh()
    {
        Name = Model.Name;
        int notes = Model.Items.Count();
        int folders = Model.Folders.Count;
        string n = notes == 1 ? "1 note" : $"{notes} notes";
        CountText = folders == 0 ? n : $"{n} · {(folders == 1 ? "1 folder" : $"{folders} folders")}";
        Preview = NoteRowVm.MakePreview(Model.Description);
        HasPreview = Preview.Length > 0;
        OnPropertyChanged(nameof(ContentsText));
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(FolderPath));
    }

    public override string ToString() => $"folder {Model.RelativePath}";
}
