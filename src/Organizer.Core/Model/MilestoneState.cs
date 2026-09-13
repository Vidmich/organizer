namespace Organizer.Core.Model;

/// <summary>
/// The done state of a milestone follows its tasks: a milestone that has tasks is done exactly
/// when all of them are done, and cannot be marked by hand. A milestone without tasks keeps the
/// state its user set. <see cref="Storage.OrganizerRepository"/> applies the rule after every
/// change of a task list.
/// </summary>
public static class MilestoneState
{
    /// <summary>True when <paramref name="milestone"/> has tasks, so its Done is derived rather than set by hand.</summary>
    public static bool IsDerived(ItemList list, TaskItem milestone) => DerivedDone(list, milestone) is not null;

    /// <summary>The done state the tasks of <paramref name="milestone"/> dictate, or null when it has no tasks (or is not a milestone).</summary>
    public static bool? DerivedDone(ItemList list, TaskItem milestone)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(milestone);
        if (!milestone.IsMilestone)
        {
            return null;
        }

        bool any = false;
        bool all = true;
        foreach (Item child in ItemTree.ChildrenOf(list, milestone))
        {
            any = true;
            if (child is TaskItem { Done: false })
            {
                all = false;
            }
        }

        return any ? all : null;
    }

    /// <summary>Sets <paramref name="milestone"/>'s Done to the derived state when it has tasks; true when that changed it.</summary>
    public static bool Apply(ItemList list, TaskItem milestone)
    {
        if (DerivedDone(list, milestone) is not { } done || done == milestone.Done)
        {
            return false;
        }

        milestone.Done = done;
        return true;
    }

    /// <summary>Brings every milestone of <paramref name="list"/> in line with its tasks; returns the ones that changed.</summary>
    public static List<TaskItem> Reconcile(ItemList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var changed = new List<TaskItem>();
        if (list.Type != ListType.Tasks)
        {
            return changed;
        }

        foreach (TaskItem milestone in list.Items.OfType<TaskItem>().Where(t => t.IsMilestone).ToList())
        {
            if (Apply(list, milestone))
            {
                changed.Add(milestone);
            }
        }

        return changed;
    }
}
