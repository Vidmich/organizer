using System.Collections.ObjectModel;

namespace Organizer.Presentation;

/// <summary>
/// Brings a list that a view is bound to in line with what it should show, without replacing it:
/// a list view keeps its scroll position, selection and item containers only for the entries that
/// stay. Entries are compared by reference.
/// </summary>
public static class CollectionSync
{
    /// <summary>
    /// Turns <paramref name="target"/> into <paramref name="desired"/> with removes, moves and
    /// inserts only (moves are <see cref="ObservableCollection{T}.Move"/> where available, so a bound
    /// view sees one move instead of a remove and an insert). <paramref name="desired"/> must not
    /// contain an entry twice. <paramref name="useMove"/> false moves by removing and inserting, for
    /// views that ignore a move (the WinUI <c>TreeView</c>).
    /// </summary>
    public static void Reconcile<T>(IList<T> target, IReadOnlyList<T> desired, bool useMove = true)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);
        var wanted = new HashSet<T>(desired, ReferenceEqualityComparer.Instance);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (int i = 0; i < desired.Count; i++)
        {
            T want = desired[i];
            if (i < target.Count && ReferenceEquals(target[i], want))
            {
                continue;
            }

            int current = IndexOf(target, want, i + 1);
            if (current < 0)
            {
                target.Insert(i, want);
            }
            else if (useMove && target is ObservableCollection<T> observable)
            {
                observable.Move(current, i);
            }
            else
            {
                target.RemoveAt(current);
                target.Insert(i, want);
            }
        }

        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1); // only when target held an entry twice
        }
    }

    /// <summary>
    /// Updates <paramref name="rows"/> position by position from <paramref name="sources"/>: rows that
    /// have a source are kept and updated, missing ones are created, extra ones dropped from the end.
    /// For rows that stand for "the n-th entry of something" (the checkbox items of a body).
    /// </summary>
    public static void UpdateByPosition<TRow, TSource>(IList<TRow> rows, IReadOnlyList<TSource> sources, Func<TSource, TRow> create, Action<TRow, TSource> update)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(update);
        while (rows.Count > sources.Count)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        for (int i = 0; i < sources.Count; i++)
        {
            if (i < rows.Count)
            {
                update(rows[i], sources[i]);
            }
            else
            {
                rows.Add(create(sources[i]));
            }
        }
    }

    /// <summary>Removes the entries of <paramref name="target"/> that are not in <paramref name="keep"/> (the first half of <see cref="Reconcile{T}"/>, for callers that must remove from several lists before inserting into any).</summary>
    public static void RemoveMissing<T>(IList<T> target, IReadOnlySet<T> keep)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(keep);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }
    }

    private static int IndexOf<T>(IList<T> list, T item, int start)
        where T : class
    {
        for (int j = start; j < list.Count; j++)
        {
            if (ReferenceEquals(list[j], item))
            {
                return j;
            }
        }

        return -1;
    }
}
