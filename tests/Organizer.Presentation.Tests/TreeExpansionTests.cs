namespace Organizer.Presentation.Tests;

public class TreeExpansionTests
{
    private sealed record Node(string Path, bool IsExpanded, bool DefaultExpanded = true, bool CanRecordCollapsed = true) : IExpandableNode;

    [Fact]
    public void Only_nodes_that_differ_from_their_default_are_recorded()
    {
        var state = TreeExpansion.Of([
            new Node("P", IsExpanded: true),
            new Node("P/Tasks", IsExpanded: false),
            new Node("P/Tasks/1", IsExpanded: true, DefaultExpanded: false), // a done milestone the user opened
            new Node("P/Tasks/4", IsExpanded: false, DefaultExpanded: false), // a done milestone left closed
        ]);

        state.Collapsed.Should().BeEquivalentTo(["P/Tasks"]);
        state.Expanded.Should().BeEquivalentTo(["P/Tasks/1"]);
    }

    [Fact]
    public void An_empty_container_is_not_recorded_as_collapsed()
    {
        var state = TreeExpansion.Of([new Node("P/Notes/Empty", IsExpanded: false, CanRecordCollapsed: false)]);

        state.Collapsed.Should().BeEmpty();
    }

    [Fact]
    public void For_uses_the_recorded_state_and_else_the_default()
    {
        var state = new TreeExpansion(collapsed: ["P/Tasks"], expanded: ["P/Tasks/1"]);

        state.For(new Node("P/Tasks", IsExpanded: true)).Should().BeFalse("recorded collapsed");
        state.For(new Node("P/Tasks/1", IsExpanded: false, DefaultExpanded: false)).Should().BeTrue("recorded open");
        state.For(new Node("P/Tasks/2", IsExpanded: false)).Should().BeTrue("nothing recorded, default open");
        state.For(new Node("P/Tasks/3", IsExpanded: true, DefaultExpanded: false)).Should().BeFalse("nothing recorded, a done milestone starts closed");
    }

    [Fact]
    public void Recording_and_applying_round_trips()
    {
        Node[] nodes =
        [
            new("A", IsExpanded: false), new("A/L", IsExpanded: true),
            new("A/L/1", IsExpanded: true, DefaultExpanded: false), new("A/L/2", IsExpanded: false, DefaultExpanded: false),
        ];

        TreeExpansion state = TreeExpansion.Of(nodes);

        nodes.Select(state.For).Should().Equal(nodes.Select(n => n.IsExpanded));
    }

    [Fact]
    public void Paths_are_case_sensitive()
    {
        var state = new TreeExpansion(collapsed: ["P/Tasks"], expanded: []);

        state.For(new Node("p/tasks", IsExpanded: true)).Should().BeTrue();
    }
}
