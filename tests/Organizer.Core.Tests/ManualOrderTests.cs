using Organizer.Core.Storage;

namespace Organizer.Core.Tests;

public sealed class ManualOrderTests
{
    [Fact]
    public void Empty_and_already_increasing_sequences_are_unchanged()
    {
        ManualOrder.Assign([]).Should().BeEmpty();
        ManualOrder.Assign([0, 10, 20]).Should().Equal(0, 10, 20);
        ManualOrder.Assign([3, 7, 100]).Should().Equal(3, 7, 100);
        ManualOrder.Assign([5]).Should().Equal(5);
    }

    [Fact]
    public void A_moved_entry_takes_the_middle_of_the_gap_and_nothing_else_changes()
    {
        // c moved between a and b: only c gets a new value
        ManualOrder.Assign([0, 20, 10]).Should().Equal(0, 5, 10);
        // moved to the front, room below the first kept value
        ManualOrder.Assign([20, 10, 30]).Should().Equal(4, 10, 30);
        // two entries share one gap
        ManualOrder.Assign([0, 50, 60, 10, 20, 30]).Should().Equal(0, 3, 6, 10, 20, 30);
    }

    [Fact]
    public void Entries_moved_to_the_end_continue_in_steps()
    {
        ManualOrder.Assign([10, 20, 0]).Should().Equal(10, 20, 30);
        ManualOrder.Assign([10, 20, 5, 0]).Should().Equal(10, 20, 30, 40);
    }

    [Fact]
    public void When_the_gap_is_too_small_the_rest_is_renumbered_in_steps()
    {
        // sequential values leave no room before 0
        ManualOrder.Assign([2, 0, 1]).Should().Equal(0, 10, 20);
        // 3 and 4 do not fit between 0 and 1: everything from there on is renumbered
        ManualOrder.Assign([0, 3, 4, 1, 2, 10]).Should().Equal(0, 10, 20, 30, 40, 50);
        // the prefix that fits is kept
        ManualOrder.Assign([0, 10, 12, 11, 20]).Should().Equal(0, 10, 20, 30, 40);
        // a gap of one value is enough for one entry
        ManualOrder.Assign([1, 5, 6, 2, 9]).Should().Equal(1, 5, 6, 7, 9);
    }

    [Fact]
    public void Duplicate_values_are_resolved()
    {
        ManualOrder.Assign([0, 0, 0]).Should().Equal(0, 10, 20);
        ManualOrder.Assign([5, 5, 6]).Should().Equal(2, 5, 6);
    }

    [Fact]
    public void Result_is_always_strictly_increasing_and_non_negative()
    {
        var random = new Random(12);
        for (int round = 0; round < 200; round++)
        {
            int[] values = Enumerable.Range(0, random.Next(1, 12)).Select(_ => random.Next(0, 30)).ToArray();
            int[] result = ManualOrder.Assign(values);

            result.Should().HaveCount(values.Length);
            result.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
            result[0].Should().BeGreaterThanOrEqualTo(0);
        }
    }

    [Fact]
    public void Next_leaves_a_gap_after_the_largest_value()
    {
        ManualOrder.Next([]).Should().Be(0);
        ManualOrder.Next([0]).Should().Be(10);
        ManualOrder.Next([30, 5, 12]).Should().Be(40);
    }
}
