using CommunityToolkit.Mvvm.ComponentModel;
using Organizer.Core.Markdown;
using Organizer.Core.Model;

namespace Organizer.App.ViewModels;

/// <summary>
/// One task of a milestone as the milestone's page lists it (see <see cref="ItemPageViewModel.MilestoneTasks"/>):
/// the Done checkbox saves the task, the rest is read-only; opening the task shows its own page.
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
            IReadOnlyList<ChecklistItem> subTasks = Checklist.Parse(Model.Body);
            ShowsProgress = subTasks.Count > 0;
            ProgressText = subTasks.Count > 0 ? $"{subTasks.Count(i => i.Done)}/{subTasks.Count}" : "";
        }
        finally
        {
            _syncing = false;
        }
    }

    partial void OnDoneChanged(bool value)
    {
        if (!_syncing && value != Model.Done)
        {
            _owner.SetMilestoneTaskDone(this, value);
        }
    }

    public override string ToString() => $"#{Id} {Title}";
}
