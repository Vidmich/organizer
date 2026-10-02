using Organizer.Core.Model;

namespace Organizer.Presentation.Tests;

public class TaskLayoutTests
{
    private sealed class Sub(string text, bool done) : ISubTaskLayoutRow
    {
        public string Text { get; } = text;

        public bool Done { get; } = done;
    }

    private sealed class Row(TaskItem model, params Sub[] subTasks) : ITaskLayoutRow<Sub>
    {
        public TaskItem Model { get; } = model;

        public bool IsExpanded { get; set; } = true;

        public IReadOnlyList<Sub> SubTasks { get; } = subTasks;
    }

    private static Row Task(int id, string title, int? parent = null, bool done = false, int order = 0, params Sub[] subs) =>
        new(new TaskItem { Id = id, Title = title, ParentId = parent, Done = done, Order = order == 0 ? id * 10 : order }, subs);

    private static Row Milestone(int id, string title, bool done = false, int order = 0) =>
        new(new TaskItem { Id = id, Title = title, IsMilestone = true, Done = done, Order = order == 0 ? id * 10 : order });

    private static readonly Comparison<Row> ByOrder = (a, b) => a.Model.Order.CompareTo(b.Model.Order);

    private static List<TaskLayoutEntry<Row, Sub>> Build(IEnumerable<Row> rows, bool hideCompleted = false, string filter = "") =>
        TaskLayout.Build<Row, Sub>(
            rows,
            r => filter.Length == 0 || r.Model.Title.Contains(filter, StringComparison.OrdinalIgnoreCase),
            ByOrder,
            hideCompleted,
            filtering: filter.Length > 0);

    /// <summary>The layout as lines: "T title", "  T title" (indented), "S text", "H 1/3" (header done/total).</summary>
    private static List<string> Lines(IEnumerable<TaskLayoutEntry<Row, Sub>> layout) => layout.Select(e => e.Kind switch
    {
        TaskLayoutKind.Task => (e.Indented ? "  " : "") + "T " + e.Row!.Model.Title,
        TaskLayoutKind.SubTask => (e.Indented ? "  " : "") + "S " + e.SubTask!.Text,
        _ => $"H {e.Done}/{e.Total}",
    }).ToList();

    [Fact]
    public void Without_milestones_tasks_are_flat_with_their_sub_tasks()
    {
        var layout = Build([Task(2, "b"), Task(1, "a", subs: [new Sub("x", false), new Sub("y", true)])]);

        Lines(layout).Should().Equal("T a", "S x", "S y", "T b");
        layout[0].CanExpand.Should().BeTrue("it has sub-tasks");
        layout[3].CanExpand.Should().BeFalse();
    }

    [Fact]
    public void Milestones_hold_their_tasks_and_the_rest_is_unscheduled()
    {
        var layout = Build([
            Milestone(1, "Release"),
            Task(2, "docs", parent: 1, done: true),
            Task(3, "ship", parent: 1),
            Task(4, "loose"),
            Task(5, "broken link", parent: 99),
            Task(6, "under a task", parent: 4),
        ]);

        Lines(layout).Should().Equal("T Release", "  T docs", "  T ship", "H 0/3", "  T loose", "  T broken link", "  T under a task");
        TaskLayoutEntry<Row, Sub> release = layout[0];
        (release.Done, release.Total, release.CanExpand).Should().Be((1, 2, true));
    }

    [Fact]
    public void Milestones_and_tasks_follow_the_sort_within_their_group()
    {
        var layout = Build([
            Milestone(1, "Second", order: 200), Milestone(2, "First", order: 100),
            Task(3, "late", parent: 2, order: 900), Task(4, "early", parent: 2, order: 50),
        ]);

        Lines(layout).Should().Equal("T First", "  T early", "  T late", "T Second");
        layout[3].CanExpand.Should().BeFalse("an empty milestone has nothing to open");
    }

    [Fact]
    public void Collapsed_rows_hide_what_is_under_them()
    {
        Row release = Milestone(1, "Release");
        Row docs = Task(2, "docs", parent: 1, subs: [new Sub("outline", false)]);
        Row loose = Task(3, "loose", subs: [new Sub("one", false)]);
        release.IsExpanded = false;
        loose.IsExpanded = false;

        var layout = Build([release, docs, loose]);

        Lines(layout).Should().Equal("T Release", "H 0/1", "  T loose");
        layout[0].CanExpand.Should().BeTrue("the chevron stays live to open it again");
        layout[2].CanExpand.Should().BeTrue();
    }

    [Fact]
    public void A_filter_never_hides_a_match_behind_a_collapsed_row()
    {
        Row release = Milestone(1, "Release");
        release.IsExpanded = false;

        var layout = Build([release, Task(2, "write docs", parent: 1), Task(3, "ship", parent: 1)], filter: "docs");

        Lines(layout).Should().Equal("T Release", "  T write docs");
    }

    [Fact]
    public void A_milestone_is_shown_for_its_matching_tasks_and_counts_all_of_them()
    {
        var layout = Build([Milestone(1, "Release"), Task(2, "write docs", parent: 1, done: true), Task(3, "ship", parent: 1)], filter: "docs");

        layout[0].Row!.Model.Title.Should().Be("Release");
        (layout[0].Done, layout[0].Total).Should().Be((1, 2), "the progress counts hidden tasks too");
    }

    [Fact]
    public void Hide_completed_hides_done_tasks_ticked_sub_tasks_and_finished_milestones()
    {
        var layout = Build(
        [
            Milestone(1, "Done release", done: true), Task(2, "old", parent: 1, done: true),
            Milestone(3, "Open release"), Task(4, "todo", parent: 3, subs: [new Sub("ticked", true), new Sub("open", false)]),
            Task(5, "finished", done: true),
        ],
            hideCompleted: true);

        Lines(layout).Should().Equal("T Open release", "  T todo", "  S open");
    }

    [Fact]
    public void A_task_whose_sub_tasks_are_all_hidden_has_no_chevron()
    {
        var layout = Build([Task(1, "t", subs: [new Sub("ticked", true)])], hideCompleted: true);

        layout.Should().ContainSingle().Which.CanExpand.Should().BeFalse();
    }

    [Fact]
    public void The_header_appears_only_when_unscheduled_tasks_are_shown()
    {
        Lines(Build([Milestone(1, "Release"), Task(2, "in", parent: 1)])).Should().Equal("T Release", "  T in");
        Lines(Build([Milestone(1, "Release"), Task(2, "done", done: true)], hideCompleted: true)).Should().Equal("T Release");
    }

    [Fact]
    public void Two_milestones_with_one_id_do_not_break_the_list()
    {
        // A hand-edited list can hold an id twice; the old code threw building its dictionary.
        var layout = Build([Milestone(1, "A", order: 10), Milestone(1, "B", order: 20), Task(2, "t", parent: 1)]);

        Lines(layout).Should().Equal("T A", "  T t", "T B");
    }

    [Fact]
    public void An_empty_list_lays_out_nothing()
    {
        Build([]).Should().BeEmpty();
    }
}
