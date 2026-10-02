using Organizer.Core.Model;

namespace Organizer.Presentation;

/// <summary>A sub-task row (a checkbox item of a task's body) as <see cref="TaskLayout"/> sees it.</summary>
public interface ISubTaskLayoutRow
{
    bool Done { get; }
}

/// <summary>A task or milestone row as <see cref="TaskLayout"/> sees it.</summary>
public interface ITaskLayoutRow<out TSub>
    where TSub : ISubTaskLayoutRow
{
    TaskItem Model { get; }

    /// <summary>False while the rows under this one (a milestone's tasks, the sub-tasks) are hidden.</summary>
    bool IsExpanded { get; }

    /// <summary>The checkbox items of the body, in order.</summary>
    IReadOnlyList<TSub> SubTasks { get; }
}

public enum TaskLayoutKind
{
    /// <summary>A task or milestone (<see cref="TaskLayoutEntry{TRow, TSub}.Row"/>).</summary>
    Task,

    /// <summary>A checkbox item of the task above it (<see cref="TaskLayoutEntry{TRow, TSub}.SubTask"/>).</summary>
    SubTask,

    /// <summary>The "Unscheduled" header above the tasks without a milestone (only when there are milestones).</summary>
    UnscheduledHeader,
}

/// <summary>One row of a laid-out tasks list.</summary>
/// <param name="Indented">A task under its milestone (or under the "Unscheduled" header), or a sub-task of such a task.</param>
/// <param name="CanExpand">For a task row: there are rows under it to hide or show (its sub-tasks, a milestone's tasks).</param>
/// <param name="Done">For a milestone row: its tasks that are done. For the header: the unscheduled tasks that are done.</param>
/// <param name="Total">For a milestone row: all its tasks. For the header: all unscheduled tasks. Hidden ones count.</param>
public readonly record struct TaskLayoutEntry<TRow, TSub>(
    TaskLayoutKind Kind,
    TRow? Row,
    TSub? SubTask,
    bool Indented,
    bool CanExpand,
    int Done,
    int Total)
    where TRow : class
    where TSub : class;

/// <summary>
/// How a tasks list is shown: each milestone followed by its tasks, then an "Unscheduled" section
/// with the tasks that have no (valid) milestone; every task followed by the checkbox items of its
/// body. The rules:
/// <list type="bullet">
/// <item>A row is shown when it matches the filter and is not hidden as completed; a milestone is
/// also shown when any of its tasks is.</item>
/// <item>A collapsed row hides the rows under it, except while the quick filter is on: a match must never be hidden.</item>
/// <item>"Hide completed" also hides ticked sub-tasks.</item>
/// <item>Milestones, a milestone's tasks and the unscheduled tasks are each sorted by the given order.</item>
/// <item>Without milestones there is no header and nothing is indented.</item>
/// </list>
/// </summary>
public static class TaskLayout
{
    /// <param name="rows">Every task and milestone row of the list.</param>
    /// <param name="matches">Whether a row matches the quick filter (true for all when it is empty).</param>
    /// <param name="order">The selected sort.</param>
    /// <param name="hideCompleted">"Hide completed" is on.</param>
    /// <param name="filtering">The quick filter has text: collapsed rows are shown open.</param>
    public static List<TaskLayoutEntry<TRow, TSub>> Build<TRow, TSub>(
        IEnumerable<TRow> rows,
        Func<TRow, bool> matches,
        Comparison<TRow> order,
        bool hideCompleted,
        bool filtering)
        where TRow : class, ITaskLayoutRow<TSub>
        where TSub : class, ISubTaskLayoutRow
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(order);

        var all = rows.ToList();
        var milestones = all.Where(r => r.Model.IsMilestone).ToList();
        milestones.Sort(order);
        var children = new Dictionary<int, List<TRow>>();
        foreach (TRow milestone in milestones)
        {
            children.TryAdd(milestone.Model.Id, []); // two milestones with one id: the first in order takes the tasks
        }

        var unscheduled = new List<TRow>();
        foreach (TRow task in all.Where(r => !r.Model.IsMilestone))
        {
            if (task.Model.ParentId is { } parent && children.TryGetValue(parent, out List<TRow>? siblings))
            {
                siblings.Add(task);
            }
            else
            {
                unscheduled.Add(task);
            }
        }

        bool Visible(TRow r) => matches(r) && !(hideCompleted && r.Model.Done);
        bool Open(TRow r) => r.IsExpanded || filtering;

        var result = new List<TaskLayoutEntry<TRow, TSub>>(all.Count + 1);
        bool grouped = milestones.Count > 0;

        // A task row followed by its shown sub-tasks; returns the index of the task's entry and how many
        // sub-tasks it could show (shown or collapsed).
        (int At, int SubTasks) AddWithSubTasks(TRow task, bool indented, int done, int total)
        {
            int at = result.Count;
            result.Add(new(TaskLayoutKind.Task, task, null, indented, false, done, total));
            int shown = 0;
            foreach (TSub sub in task.SubTasks)
            {
                if (!(hideCompleted && sub.Done))
                {
                    shown++;
                    if (Open(task))
                    {
                        result.Add(new(TaskLayoutKind.SubTask, null, sub, indented, false, 0, 0));
                    }
                }
            }

            return (at, shown);
        }

        void SetCanExpand(int at, bool canExpand) => result[at] = result[at] with { CanExpand = canExpand };

        var seen = new HashSet<int>();
        foreach (TRow milestone in milestones)
        {
            List<TRow> kids = seen.Add(milestone.Model.Id) ? children[milestone.Model.Id] : [];
            var visibleKids = kids.Where(Visible).ToList();
            if (!Visible(milestone) && visibleKids.Count == 0)
            {
                continue;
            }

            visibleKids.Sort(order);
            (int at, int subTasks) = AddWithSubTasks(milestone, false, kids.Count(k => k.Model.Done), kids.Count);
            SetCanExpand(at, subTasks > 0 || visibleKids.Count > 0);
            if (Open(milestone))
            {
                foreach (TRow kid in visibleKids)
                {
                    (int kidAt, int kidSubTasks) = AddWithSubTasks(kid, true, 0, 0);
                    SetCanExpand(kidAt, kidSubTasks > 0);
                }
            }
        }

        var visibleUnscheduled = unscheduled.Where(Visible).ToList();
        if (visibleUnscheduled.Count > 0)
        {
            visibleUnscheduled.Sort(order);
            if (grouped)
            {
                result.Add(new(TaskLayoutKind.UnscheduledHeader, null, null, false, false, unscheduled.Count(t => t.Model.Done), unscheduled.Count));
            }

            foreach (TRow task in visibleUnscheduled)
            {
                (int at, int subTasks) = AddWithSubTasks(task, grouped, 0, 0);
                SetCanExpand(at, subTasks > 0);
            }
        }

        return result;
    }
}
