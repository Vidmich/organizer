using System.Collections;

namespace Organizer.Core.Model;

/// <summary>
/// The collections of the model (<see cref="Project.Lists"/>, <see cref="ItemList.Items"/>,
/// <see cref="ItemList.Folders"/>, <see cref="NoteFolder.Folders"/>). The model is read from several
/// threads while it changes: the MCP server answers on its own threads, the UI redraws while a
/// write from the MCP server or the file watcher lands on a background thread. Every change here
/// installs a new array, and reading (enumeration, <see cref="Count"/>, the indexer) uses whichever
/// array is current, so a reader sees the list before or after a change, never in between, and an
/// enumeration never fails with "collection was modified". Writers are serialized by a lock. A
/// change costs a copy of the list, which is cheap for lists that change a few times a second.
/// </summary>
/// <remarks>
/// Reading <see cref="Count"/> and then the indexer is two reads that may see different arrays; code
/// that must be consistent across a change enumerates (or copies with <c>ToList()</c>) once.
/// </remarks>
internal sealed class SnapshotList<T> : IList<T>, IReadOnlyList<T>
{
    private readonly Lock _lock = new();
    private T[] _items = [];

    public int Count => Current.Length;

    public bool IsReadOnly => false;

    private T[] Current => Volatile.Read(ref _items);

    public T this[int index]
    {
        get => Current[index];
        set
        {
            lock (_lock)
            {
                T[] copy = (T[])_items.Clone();
                copy[index] = value;
                Publish(copy);
            }
        }
    }

    public void Add(T item)
    {
        lock (_lock)
        {
            T[] old = _items;
            var copy = new T[old.Length + 1];
            Array.Copy(old, copy, old.Length);
            copy[^1] = item;
            Publish(copy);
        }
    }

    public void Insert(int index, T item)
    {
        lock (_lock)
        {
            T[] old = _items;
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)old.Length, nameof(index));
            var copy = new T[old.Length + 1];
            Array.Copy(old, 0, copy, 0, index);
            copy[index] = item;
            Array.Copy(old, index, copy, index + 1, old.Length - index);
            Publish(copy);
        }
    }

    public bool Remove(T item)
    {
        lock (_lock)
        {
            int index = Array.IndexOf(_items, item);
            if (index < 0)
            {
                return false;
            }

            RemoveAtLocked(index);
            return true;
        }
    }

    public void RemoveAt(int index)
    {
        lock (_lock)
        {
            RemoveAtLocked(index);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            Publish([]);
        }
    }

    /// <summary>Replaces the whole content in one step (a re-sort, a reload): readers see the old list or the new one.</summary>
    public void ReplaceAll(IEnumerable<T> items)
    {
        T[] copy = [.. items];
        lock (_lock)
        {
            Publish(copy);
        }
    }

    public bool Contains(T item) => Array.IndexOf(Current, item) >= 0;

    public int IndexOf(T item) => Array.IndexOf(Current, item);

    public void CopyTo(T[] array, int arrayIndex) => Current.CopyTo(array, arrayIndex);

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Current).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void RemoveAtLocked(int index)
    {
        T[] old = _items;
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)old.Length, nameof(index));
        var copy = new T[old.Length - 1];
        Array.Copy(old, 0, copy, 0, index);
        Array.Copy(old, index + 1, copy, index, old.Length - index - 1);
        Publish(copy);
    }

    private void Publish(T[] items) => Volatile.Write(ref _items, items);
}

/// <summary>Helpers for the model's collections.</summary>
internal static class ModelCollections
{
    /// <summary>Replaces the content of <paramref name="list"/> in one step when it is a <see cref="SnapshotList{T}"/>, else clears and refills it.</summary>
    public static void ReplaceAll<T>(this IList<T> list, IEnumerable<T> items)
    {
        if (list is SnapshotList<T> snapshot)
        {
            snapshot.ReplaceAll(items);
            return;
        }

        List<T> copy = [.. items];
        list.Clear();
        foreach (T item in copy)
        {
            list.Add(item);
        }
    }
}
