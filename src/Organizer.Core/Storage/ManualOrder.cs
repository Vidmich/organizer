namespace Organizer.Core.Storage;

/// <summary>
/// Assigns <c>order</c> values to a manually arranged sequence while changing as few of them as
/// possible: the entries whose current values already form the longest increasing run keep them,
/// the others are spread into the gaps between (or after) their kept neighbours. When a gap is too
/// small, everything from that point on is renumbered in steps of <see cref="Step"/>, which leaves
/// room for the next moves. New entries are created <see cref="Step"/> apart for the same reason.
/// </summary>
public static class ManualOrder
{
    /// <summary>Distance between renumbered values.</summary>
    public const int Step = 10;

    /// <summary>The order value for a new entry appended after the ones with <paramref name="existing"/> values.</summary>
    public static int Next(IEnumerable<int> existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        int? max = null;
        foreach (int value in existing)
        {
            max = max is { } m ? Math.Max(m, value) : value;
        }

        return max is { } last ? last + Step : 0;
    }

    /// <summary>
    /// Returns the value each position of <paramref name="current"/> should get so the sequence is
    /// strictly increasing. Positions whose value is unchanged need no write.
    /// </summary>
    public static int[] Assign(IReadOnlyList<int> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        int n = current.Count;
        var result = new int[n];
        if (n == 0)
        {
            return result;
        }

        bool[] kept = LongestIncreasingRun(current);
        int? previous = null; // value assigned to the position before the current one
        int i = 0;
        while (i < n)
        {
            if (kept[i])
            {
                result[i] = current[i];
                previous = current[i];
                i++;
                continue;
            }

            int end = i;
            while (end < n && !kept[end])
            {
                end++;
            }

            int count = end - i;
            int floor = previous ?? -1; // values must stay above this (and non-negative)
            if (end < n)
            {
                int ceiling = current[end];
                if (ceiling - floor - 1 >= count)
                {
                    int step = (ceiling - floor) / (count + 1);
                    for (int k = 0; k < count; k++)
                    {
                        result[i + k] = floor + step * (k + 1);
                    }

                    previous = result[end - 1];
                    i = end;
                    continue;
                }

                // No room before the next kept value: renumber the rest of the sequence.
                end = n;
            }

            int value = previous is { } p ? p + Step : 0;
            for (int k = i; k < end; k++)
            {
                result[k] = value;
                value += Step;
            }

            break;
        }

        return result;
    }

    /// <summary>Marks the positions of one longest strictly increasing subsequence (patience sorting, O(n log n)).</summary>
    private static bool[] LongestIncreasingRun(IReadOnlyList<int> values)
    {
        int n = values.Count;
        var tails = new int[n]; // tails[k] = index of the smallest tail of an increasing run of length k + 1
        var previous = new int[n];
        int length = 0;
        for (int i = 0; i < n; i++)
        {
            int lo = 0;
            int hi = length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (values[tails[mid]] < values[i])
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            previous[i] = lo > 0 ? tails[lo - 1] : -1;
            tails[lo] = i;
            if (lo == length)
            {
                length++;
            }
        }

        var kept = new bool[n];
        for (int k = tails[length - 1]; k >= 0; k = previous[k])
        {
            kept[k] = true;
        }

        return kept;
    }
}
