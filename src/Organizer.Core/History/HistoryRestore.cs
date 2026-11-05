using Organizer.Core.Model;

namespace Organizer.Core.History;

/// <summary>Copies an earlier version of an item onto the item itself, for restoring it.</summary>
public static class HistoryRestore
{
    /// <summary>
    /// Gives <paramref name="target"/> the title, body and tags of <paramref name="version"/>, its
    /// priority (issues and tasks both have one), and when both are of the same kind its status and
    /// labels (issues) or done, due date, milestone flag and milestone (tasks). A milestone that is
    /// no longer in the list, or no longer a milestone, is left out. Id, list, times, order and the
    /// file stay the target's.
    /// </summary>
    public static void Apply(Item version, Item target)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(target);

        target.Title = version.Title;
        target.Body = version.Body;
        target.Tags = version.Tags.ToList();

        switch (version, target)
        {
            case (Issue from, Issue to):
                to.Status = from.Status;
                to.Priority = from.Priority;
                to.Labels = from.Labels.ToList();
                break;
            case (TaskItem from, TaskItem to):
                to.Priority = from.Priority;
                to.Done = from.Done;
                to.Due = from.Due;
                to.IsMilestone = from.IsMilestone;
                to.ParentId = from.IsMilestone || from.ParentId is not { } parent || !IsMilestoneOf(to, parent) ? null : parent;
                break;
            case (Issue from, TaskItem to):
                to.Priority = from.Priority;
                break;
            case (TaskItem from, Issue to):
                to.Priority = from.Priority;
                break;
        }
    }

    private static bool IsMilestoneOf(TaskItem task, int id) =>
        id != task.Id && task.List?.Items.ToArray().Any(i => i.Id == id && i is TaskItem { IsMilestone: true }) == true;
}
