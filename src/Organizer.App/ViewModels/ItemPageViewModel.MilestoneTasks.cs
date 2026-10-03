using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Organizer.Core.Model;

namespace Organizer.App.ViewModels;

/// <summary>
/// The tasks pane of a milestone's page: its rows (tasks and their sub-tasks), ticking
/// a task or sub-task, and opening or creating a task from it.
/// </summary>
public sealed partial class ItemPageViewModel
{
    // ----- a milestone's tasks ------------------------------------------------------------------

    /// <summary>The tasks assigned to this milestone, in the list's manual order (see <see cref="MilestoneTaskVm"/>).</summary>
    private readonly List<MilestoneTaskVm> _milestoneTasks = [];

    /// <summary>What the tasks pane lists: each of <see cref="_milestoneTasks"/> followed by its <see cref="SubTaskRowVm"/> rows while expanded.</summary>
    public ObservableCollection<object> MilestoneRows { get; } = [];

    /// <summary>The tasks pane is shown for a saved milestone (nothing can be assigned to a draft yet).</summary>
    public bool ShowsMilestoneTasks => Model is TaskItem { IsMilestone: true } && !IsDraft;

    /// <summary>"2 of 5 done" / "No tasks yet".</summary>
    [ObservableProperty]
    public partial string MilestoneTasksSummary { get; set; } = "";

    // ----- the tasks pane of a milestone --------------------------------------------------------

    /// <summary>
    /// Rebuilds the tasks pane from the list: rows of tasks that stay are kept (and re-read), the
    /// rest are added or removed, and the order follows the list's manual order.
    /// </summary>
    private void RefreshMilestoneTasks()
    {
        OnPropertyChanged(nameof(ShowsMilestoneTasks));
        if (!ShowsMilestoneTasks || CurrentList is not { } list)
        {
            _milestoneTasks.Clear();
            MilestoneRows.Clear();
            MilestoneTasksSummary = "";
            return;
        }

        List<TaskItem> tasks = list.Items.OfType<TaskItem>()
            .Where(t => !t.IsMilestone && t.ParentId == Model.Id)
            .OrderBy(t => t.Order)
            .ThenBy(t => t.Id)
            .ToList();
        // Rows are matched by id: an external reload replaces the task instances. A hand-edited
        // list can hold an id twice; each row is reused once at most.
        var existing = new Dictionary<int, MilestoneTaskVm>();
        foreach (MilestoneTaskVm row in _milestoneTasks)
        {
            existing.TryAdd(row.Id, row);
        }

        _milestoneTasks.Clear();
        foreach (TaskItem task in tasks)
        {
            if (existing.Remove(task.Id, out MilestoneTaskVm? row))
            {
                row.Attach(task);
            }
            else
            {
                row = new MilestoneTaskVm(this, task);
            }

            _milestoneTasks.Add(row);
        }

        SyncMilestoneRows();
        int done = tasks.Count(t => t.Done);
        MilestoneTasksSummary = tasks.Count == 0 ? "No tasks yet" : $"{done} of {tasks.Count} done";
    }

    /// <summary>Brings <see cref="MilestoneRows"/> in line with the tasks and their expanded state, moving rather than re-creating rows.</summary>
    private void SyncMilestoneRows()
    {
        var wanted = new List<object>();
        foreach (MilestoneTaskVm task in _milestoneTasks)
        {
            wanted.Add(task);
            if (task.IsExpanded)
            {
                wanted.AddRange(task.SubTasks);
            }
        }

        CollectionSync.Reconcile(MilestoneRows, wanted);
    }

    /// <summary>A task row of the pane was expanded or collapsed: its sub-task rows appear or go.</summary>
    internal void MilestoneRowExpandedChanged() => SyncMilestoneRows();

    /// <summary>The Done checkbox of a task row in the pane: saves the task; this milestone's own Done then follows (see <see cref="MilestoneState"/>).</summary>
    internal void SetMilestoneTaskDone(MilestoneTaskVm row, bool done) => _ = RunAsync(done ? "Mark done" : "Mark not done", async () =>
    {
        if (_repository is null)
        {
            row.Refresh();
            return;
        }

        row.Model.Done = done;
        try
        {
            await _repository.SaveItemAsync(row.Model);
        }
        finally
        {
            row.Refresh(); // back to what was saved (or not)
        }
    });

    /// <summary>A sub-task checkbox of a task row in the pane: saves the task with the rewritten body.</summary>
    internal void SetMilestoneTaskBody(MilestoneTaskVm row, string body, string action) => _ = RunAsync(action, async () =>
    {
        if (_repository is null)
        {
            row.Refresh();
            return;
        }

        row.Model.Body = body;
        try
        {
            await _repository.SaveItemAsync(row.Model);
        }
        finally
        {
            row.Refresh(); // back to what was saved (or not)
            SyncMilestoneRows();
        }
    });

    /// <summary>The "New task" button of the tasks pane: opens a draft task already assigned to this milestone.</summary>
    [RelayCommand]
    private Task NewMilestoneTask() => RunAsync("Create task", () => CurrentList is { } list && ShowsMilestoneTasks
        ? _owner.StartDraftAsync(list, new TaskItem { ParentId = Model.Id })
        : Task.CompletedTask);

    /// <summary>Opens the page of a task in the tasks pane (a sub-task row opens the task it belongs to).</summary>
    [RelayCommand]
    private void OpenMilestoneTask(object? row)
    {
        TaskItem? task = row switch
        {
            MilestoneTaskVm t => t.Model,
            SubTaskRowVm { Task: MilestoneTaskVm t } => t.Model,
            _ => null,
        };
        if (task is not null)
        {
            _owner.OpenItem(task);
        }
    }
}
