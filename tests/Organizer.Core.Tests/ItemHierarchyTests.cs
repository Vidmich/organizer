using System.Diagnostics;
using Organizer.Core.Model;

namespace Organizer.Core.Tests;

public class ItemHierarchyTests
{
    /// <summary>Holds items and can be nested itself, so chains of any depth and cycles can be built (no real kind does both today).</summary>
    private sealed class Node : Item
    {
        public override ListType ListType => ListType.Tasks;

        public override bool CanHoldItems => true;

        public override bool CanBeNested => true;
    }

    private static ItemList ListOf(IEnumerable<Item> items)
    {
        var project = new Project("P", @"C:\data\P");
        var list = new ItemList(project, "Tasks", ListType.Tasks, @"C:\data\P\Tasks");
        foreach (Item item in items)
        {
            item.List = list;
            list.Items.Add(item);
        }

        return list;
    }

    [Fact]
    public void Answers_like_ItemTree_for_tasks_and_milestones()
    {
        var list = ListOf([
            new TaskItem { Id = 1, IsMilestone = true },
            new TaskItem { Id = 2, ParentId = 1 },
            new TaskItem { Id = 3, ParentId = 2 }, // under a plain task: top level
            new TaskItem { Id = 4, ParentId = 99 }, // missing parent: top level
            new TaskItem { Id = 5, ParentId = 5 }, // itself: top level
            new TaskItem { Id = 6, IsMilestone = true, ParentId = 1 }, // milestones do not nest
            new TaskItem { Id = 7, ParentId = 6 },
            new TaskItem { Id = 8, ParentId = 1 },
        ]);

        ItemHierarchy hierarchy = ItemHierarchy.Of(list);

        hierarchy.ChildrenOf(list.Items[0]).Select(i => i.Id).Should().Equal(2, 8);
        hierarchy.ChildrenOf(list.Items[5]).Select(i => i.Id).Should().Equal(7);
        hierarchy.ChildrenOf(list.Items[1]).Should().BeEmpty();
        list.Items.Select(i => hierarchy.ParentOf(i)?.Id).Should().Equal(null, 1, null, null, null, null, 6, 1);
        list.Items.Select(hierarchy.DepthOf).Should().Equal(0, 1, 0, 0, 0, 0, 1, 1);
    }

    [Fact]
    public void Every_item_on_or_leading_into_a_cycle_is_top_level()
    {
        var list = ListOf([
            new Node { Id = 1, ParentId = 2 },
            new Node { Id = 2, ParentId = 3 },
            new Node { Id = 3, ParentId = 2 }, // 2 ⇄ 3, and 1 runs into it
            new Node { Id = 4 },
            new Node { Id = 5, ParentId = 4 },
            new Node { Id = 6, ParentId = 5 },
        ]);

        ItemHierarchy hierarchy = ItemHierarchy.Of(list);

        list.Items.Select(i => hierarchy.ParentOf(i)?.Id).Should().Equal(null, null, null, null, 4, 5);
        list.Items.Select(hierarchy.DepthOf).Should().Equal(0, 0, 0, 0, 1, 2);
        hierarchy.ChildrenOf(list.Items[1]).Should().BeEmpty();
    }

    [Fact]
    public void Matches_ItemTree_on_random_lists_with_broken_links_cycles_and_duplicate_ids()
    {
        var random = new Random(7);
        for (int round = 0; round < 300; round++)
        {
            int count = random.Next(1, 25);
            var items = new List<Item>();
            for (int k = 0; k < count; k++)
            {
                int id = random.Next(1, count + 2); // duplicates happen
                int? parent = random.Next(4) == 0 ? null : random.Next(0, count + 3); // missing ids happen
                items.Add(random.Next(3) switch
                {
                    0 => new TaskItem { Id = id, ParentId = parent, IsMilestone = random.Next(2) == 0 },
                    _ => new Node { Id = id, ParentId = parent },
                });
            }

            ItemList list = ListOf(items);
            ItemHierarchy hierarchy = ItemHierarchy.Of(list);
            foreach (Item item in list.Items)
            {
                hierarchy.ParentOf(item).Should().BeSameAs(ItemTree.ParentOf(list, item), $"round {round}, item {item.Id}");
                hierarchy.DepthOf(item).Should().Be(ItemTree.AncestorsOf(list, item).Count(), $"round {round}, item {item.Id}");
                hierarchy.ChildrenOf(item).Should().Equal(
                    list.Items.Where(i => ItemTree.ParentOf(list, i) is { } p && p.Id == item.Id),
                    $"round {round}, item {item.Id}");
            }
        }
    }

    [Fact]
    public void Is_a_snapshot_until_rebuilt()
    {
        var list = ListOf([new TaskItem { Id = 1, IsMilestone = true }, new TaskItem { Id = 2 }]);
        ItemHierarchy before = ItemHierarchy.Of(list);

        list.Items[1].ParentId = 1;

        before.ChildrenOf(list.Items[0]).Should().BeEmpty();
        ItemHierarchy.Of(list).ChildrenOf(list.Items[0]).Should().ContainSingle();
    }

    [Fact]
    public void The_milestone_rule_stays_linear_on_a_large_list()
    {
        // 200 milestones with 20 tasks each: resolving the links per milestone and per task (as it
        // used to be) took seconds; the rule runs after every save of a task.
        var items = new List<Item>();
        int id = 0;
        for (int m = 0; m < 200; m++)
        {
            int milestone = ++id;
            items.Add(new TaskItem { Id = milestone, IsMilestone = true });
            for (int t = 0; t < 20; t++)
            {
                items.Add(new TaskItem { Id = ++id, ParentId = milestone, Done = true });
            }
        }

        ItemList list = ListOf(items);
        long started = Stopwatch.GetTimestamp();
        List<TaskItem> changed = MilestoneState.Reconcile(list);

        changed.Should().HaveCount(200, "every milestone's tasks are done");
        Stopwatch.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(1));
    }
}
