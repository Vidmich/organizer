using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Organizer.Presentation;

namespace Organizer.Presentation.Tests;

public class CollectionSyncTests
{
    private sealed record Row(string Name)
    {
        public override string ToString() => Name;
    }

    private static readonly Row A = new("a"), B = new("b"), C = new("c"), D = new("d"), E = new("e");

    [Fact]
    public void Reconcile_reaches_the_desired_order_and_keeps_the_instances()
    {
        var target = new ObservableCollection<Row> { A, B, C, D };

        CollectionSync.Reconcile(target, [D, B, E, A]);

        target.Should().Equal(D, B, E, A);
        target[1].Should().BeSameAs(B);
    }

    [Fact]
    public void Reconcile_moves_instead_of_removing_and_inserting()
    {
        var target = new ObservableCollection<Row> { A, B, C };
        var changes = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => changes.Add(e.Action);

        CollectionSync.Reconcile(target, [C, A, B]);

        target.Should().Equal(C, A, B);
        changes.Should().Equal(NotifyCollectionChangedAction.Move);
    }

    [Fact]
    public void Reconcile_of_an_unchanged_list_raises_nothing()
    {
        var target = new ObservableCollection<Row> { A, B, C };
        int changes = 0;
        target.CollectionChanged += (_, _) => changes++;

        CollectionSync.Reconcile(target, [A, B, C]);

        changes.Should().Be(0);
    }

    [Fact]
    public void Reconcile_compares_by_reference_not_by_equality()
    {
        var twin = new Row("a"); // equal to A as a record, but another row
        var target = new List<Row> { A };

        CollectionSync.Reconcile(target, [twin]);

        target.Should().ContainSingle().Which.Should().BeSameAs(twin);
    }

    [Fact]
    public void Reconcile_works_on_plain_lists_and_empties()
    {
        var target = new List<Row> { A, B };
        CollectionSync.Reconcile(target, []);
        target.Should().BeEmpty();

        CollectionSync.Reconcile(target, [C, A]);
        target.Should().Equal(C, A);

        CollectionSync.Reconcile(target, [A, C]);
        target.Should().Equal(A, C);
    }

    [Fact]
    public void Reconcile_drops_an_entry_the_target_held_twice()
    {
        var target = new List<Row> { A, B, A };

        CollectionSync.Reconcile(target, [B, A]);

        target.Should().Equal(B, A);
    }

    [Fact]
    public void Reconcile_matches_on_random_permutations()
    {
        var random = new Random(5);
        Row[] pool = Enumerable.Range(0, 30).Select(i => new Row("r" + i)).ToArray();
        for (int round = 0; round < 200; round++)
        {
            var target = new ObservableCollection<Row>(pool.Where(_ => random.Next(2) == 0).OrderBy(_ => random.Next()));
            Row[] desired = pool.Where(_ => random.Next(2) == 0).OrderBy(_ => random.Next()).ToArray();

            CollectionSync.Reconcile(target, desired);

            target.Should().Equal(desired);
        }
    }

    [Fact]
    public void UpdateByPosition_keeps_rows_updates_them_and_trims_or_extends()
    {
        var rows = new List<string[]> { new[] { "old0" }, new[] { "old1" }, new[] { "old2" } };
        string[] first = rows[0];

        CollectionSync.UpdateByPosition(rows, ["x", "y"], s => new[] { "new " + s }, (row, s) => row[0] = s);

        rows.Should().HaveCount(2);
        rows[0].Should().BeSameAs(first);
        rows.Select(r => r[0]).Should().Equal("x", "y");

        CollectionSync.UpdateByPosition(rows, ["p", "q", "r"], s => new[] { "new " + s }, (row, s) => row[0] = s);

        rows.Select(r => r[0]).Should().Equal("p", "q", "new r");
        rows[0].Should().BeSameAs(first);
    }

    [Fact]
    public void Without_moves_a_move_is_a_remove_and_an_insert()
    {
        var target = new ObservableCollection<Row> { A, B, C };
        var changes = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => changes.Add(e.Action);

        CollectionSync.Reconcile(target, [C, A, B], useMove: false);

        target.Should().Equal(C, A, B);
        changes.Should().Equal(NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add);
    }

    [Fact]
    public void RemoveMissing_keeps_only_the_wanted_entries_in_their_order()
    {
        var target = new List<Row> { A, B, C, D };

        CollectionSync.RemoveMissing(target, new HashSet<Row>([D, B], ReferenceEqualityComparer.Instance));

        target.Should().Equal(B, D);
    }
}
