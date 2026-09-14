using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Organizer.Core.Markdown;
using Organizer.Core.Model;

namespace Organizer.App.ViewModels;

/// <summary>
/// One task of a milestone as the milestone's page lists it (see <see cref="ItemPageViewModel.MilestoneRows"/>):
/// the Done checkbox saves the task, the rest is read-only; opening the task shows its own page. The checkbox
/// items of the body follow as <see cref="SubTasks"/> rows while the task is expanded, as on the list page.
/// </summary>
public sealed partial class MilestoneTaskVm : ObservableObject
{
    private readonly ItemPageViewModel _owner;
    private bool _syncing;

    public MilestoneTaskVm(ItemPageViewModel owner, TaskItem model)
    {
        _owner = owner;
        Model = model;
        Refresh();
    }

    /// <summary>The backing task. Replaced by <see cref="Attach"/> when an external reload swaps the instance.</summary>
    public TaskItem Model { get; private set; }

    public int Id => Model.Id;

    [ObservableProperty]
    public partial bool Done { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial string IdText { get; set; } = "";

    [ObservableProperty]
    public partial string DueText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsOverdue { get; set; }

    [ObservableProperty]
    public partial PriorityOption Priority { get; set; } = ListOptions.Priorities[1];

    /// <summary>"2/5" for a task whose body has checkbox items; empty otherwise.</summary>
    [ObservableProperty]
    public partial string ProgressText { get; set; } = "";

    [ObservableProperty]
    public partial bool ShowsProgress { get; set; }

    /// <summary>The checkbox items of the body (<see cref="Checklist"/>), shown as rows under this one. Instances are kept across refreshes.</summary>
    public List<MilestoneSubTaskVm> SubTasks { get; } = [];

    /// <summary>False while the sub-task rows are hidden.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpanderGlyph))]
    [NotifyPropertyChangedFor(nameof(ExpanderToolTip))]
    public partial bool IsExpanded { get; set; } = true;

    /// <summary>True when there are sub-task rows to hide or show (the chevron is live; its slot stays so titles line up).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpanderOpacity))]
    public partial bool CanExpand { get; set; }

    public double ExpanderOpacity => CanExpand ? 1 : 0;

    public string ExpanderGlyph => IsExpanded ? "\uE70D" : "\uE76C";

    public string ExpanderToolTip => IsExpanded ? "Collapse" : "Expand";

    /// <summary>Points the row at a replacement instance of the same task and refreshes.</summary>
    public void Attach(TaskItem model)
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
            Done = Model.Done;
            Title = Model.Title.Length > 0 ? Model.Title : $"#{Model.Id}";
            IdText = $"#{Model.Id}";
            DueText = ListOptions.DueText(Model.Due);
            IsOverdue = !Model.Done && Model.Due is { } due && due < DateOnly.FromDateTime(DateTime.Today);
            Priority = ListOptions.ForPriority(Model.Priority);
            RefreshSubTasks();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RefreshSubTasks()
    {
        IReadOnlyList<ChecklistItem> items = Checklist.Parse(Model.Body);
        while (SubTasks.Count > items.Count)
        {
            SubTasks.RemoveAt(SubTasks.Count - 1);
        }

        for (int i = 0; i < items.Count; i++)
        {
            if (i < SubTasks.Count)
            {
                SubTasks[i].Update(items[i]);
            }
            else
            {
                SubTasks.Add(new MilestoneSubTaskVm(this, items[i]));
            }
        }

        ShowsProgress = items.Count > 0;
        ProgressText = items.Count > 0 ? $"{items.Count(i => i.Done)}/{items.Count}" : "";
        CanExpand = items.Count > 0;
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    partial void OnIsExpandedChanged(bool value) => _owner.MilestoneRowExpandedChanged();

    partial void OnDoneChanged(bool value)
    {
        if (!_syncing && value != Model.Done)
        {
            _owner.SetMilestoneTaskDone(this, value);
        }
    }

    /// <summary>Ticks or clears one sub-task in the body and saves the task.</summary>
    internal void SetSubTaskDone(MilestoneSubTaskVm subTask, bool done)
    {
        string body = Checklist.SetDone(Model.Body, subTask.Line, done);
        if (body != Model.Body)
        {
            _owner.SetMilestoneTaskBody(this, body, done ? "Tick sub-task" : "Untick sub-task");
        }
    }

    public override string ToString() => $"#{Id} {Title}";
}

/// <summary>
/// One checkbox item of a milestone task's body, shown as an indented row under the task on the
/// milestone's page. Ticking it rewrites that line of the body and saves the task.
/// </summary>
public sealed partial class MilestoneSubTaskVm : ObservableObject
{
    private bool _syncing;

    public MilestoneSubTaskVm(MilestoneTaskVm task, ChecklistItem item)
    {
        Task = task;
        Update(item);
    }

    public MilestoneTaskVm Task { get; }

    /// <summary>Line of the body the item sits on.</summary>
    public int Line { get; private set; }

    [ObservableProperty]
    public partial bool Done { get; set; }

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    public void Update(ChecklistItem item)
    {
        _syncing = true;
        try
        {
            Line = item.Line;
            Done = item.Done;
            Text = NoteRowVm.PlainText(item.Text);
        }
        finally
        {
            _syncing = false;
        }
    }

    partial void OnDoneChanged(bool value)
    {
        if (!_syncing)
        {
            Task.SetSubTaskDone(this, value);
        }
    }

    public override string ToString() => $"[{(Done ? 'x' : ' ')}] {Text}";
}
