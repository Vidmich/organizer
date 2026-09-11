using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// Produces a detached copy of an item for another list, converting between item types on a
/// best-effort basis. Id, file path and list membership are never copied; the target list assigns them.
/// </summary>
public static class ItemConverter
{
    /// <summary>
    /// Copies <paramref name="source"/> into a new item of <paramref name="targetType"/>.
    /// <list type="bullet">
    /// <item>Issue → Task: <c>done</c> = status is Resolved/Closed; priority kept; labels merged into tags.</item>
    /// <item>Task → Issue: <c>status</c> = Closed when done, else Open; priority kept; due/parent/milestone dropped.</item>
    /// <item>Anything → Note: only the common fields; issue labels merged into tags.</item>
    /// <item>Task → Task: <c>parent</c> is dropped because milestone ids belong to the source list.</item>
    /// </list>
    /// </summary>
    public static Item Convert(Item source, ListType targetType)
    {
        ArgumentNullException.ThrowIfNull(source);

        var target = Item.CreateFor(targetType);
        CopyCommon(source, target);

        switch (source, target)
        {
            case (Issue from, Issue to):
                to.Status = from.Status;
                to.Priority = from.Priority;
                to.Labels = [.. from.Labels];
                break;

            case (Issue from, TaskItem to):
                to.Done = from.IsClosed;
                to.Priority = from.Priority;
                MergeInto(to.Tags, from.Labels);
                break;

            case (Issue from, Note to):
                MergeInto(to.Tags, from.Labels);
                break;

            case (TaskItem from, Issue to):
                to.Status = from.Done ? IssueStatus.Closed : IssueStatus.Open;
                to.Priority = from.Priority;
                break;

            case (TaskItem from, TaskItem to):
                to.Done = from.Done;
                to.Due = from.Due;
                to.Priority = from.Priority;
                to.IsMilestone = from.IsMilestone;
                break;
        }

        return target;
    }

    private static void CopyCommon(Item from, Item to)
    {
        to.Title = from.Title;
        to.Body = from.Body;
        to.Created = from.Created;
        to.Updated = from.Updated;
        to.Order = from.Order;
        to.LineEnding = from.LineEnding;
        to.Tags = [.. from.Tags];
        foreach (var kv in from.ExtraFields)
        {
            to.ExtraFields[kv.Key] = kv.Value;
        }
    }

    private static void MergeInto(IList<string> tags, IEnumerable<string> extra)
    {
        foreach (string s in extra)
        {
            if (!tags.Contains(s, StringComparer.OrdinalIgnoreCase))
            {
                tags.Add(s);
            }
        }
    }
}
