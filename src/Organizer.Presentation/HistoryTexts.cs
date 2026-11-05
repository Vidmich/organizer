using Organizer.Core.History;
using Organizer.Core.Model;

namespace Organizer.Presentation;

/// <summary>How the versions on the history page of an issue or task are described.</summary>
public static class HistoryTexts
{
    /// <summary>"Edited in the app", "Created by an AI assistant", "Changed outside Organizer", ...</summary>
    public static string Header(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsUnrecorded)
        {
            return entry.Kind == HistoryKind.Recorded ? "Current version" : "Changed outside Organizer";
        }

        string by = entry.Source switch
        {
            HistorySource.App => " in the app",
            HistorySource.Mcp => " by an AI assistant",
            HistorySource.Outside => " outside Organizer",
            _ => "",
        };
        return entry.Kind switch
        {
            HistoryKind.Recorded => "Version from before history was kept",
            HistoryKind.Created => "Created" + by,
            HistoryKind.Moved => "Moved" + by,
            HistoryKind.Restored => "Earlier version restored" + by,
            _ => entry.Source == HistorySource.Outside ? "Changed outside Organizer" : "Edited" + by,
        };
    }

    /// <summary>A line under the header of an unrecorded version, or empty.</summary>
    public static string Note(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return !entry.IsUnrecorded ? ""
            : entry.Kind == HistoryKind.Recorded ? "History starts with the next change."
            : "The file changed while Organizer did not see it; the next change records this version.";
    }

    /// <summary>The glyph (Segoe Fluent Icons) for who made a version.</summary>
    public static string Glyph(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Kind switch
        {
            HistoryKind.Created => "", // Add
            HistoryKind.Moved => "", // MoveToFolder
            HistoryKind.Restored => "", // Undo
            HistoryKind.Recorded => "", // History
            _ => entry.Source switch
            {
                HistorySource.Mcp => "", // Robot
                HistorySource.Outside => "", // Document
                _ => "", // Edit
            },
        };
    }

    /// <summary>"Status: open → resolved", "Labels: none → bug, ui", "Body edited" (last), one per change.</summary>
    public static IReadOnlyList<string> Changes(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var lines = entry.Changes.Select(Change).ToList();
        if (entry.BodyChanged)
        {
            lines.Add("Body edited");
        }

        return lines;
    }

    /// <summary>"Status: open → resolved"; a missing value reads "none".</summary>
    public static string Change(FieldChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return $"{HistoryDiff.DisplayName(change.Field)}: {change.From ?? "none"} → {change.To ?? "none"}";
    }

    /// <summary>The fields of a version in one line: "Resolved · High · Labels: bug · Tags: ui" (issues), "Done · Due 2026-12-01 · Medium" (tasks).</summary>
    public static string Fields(Item version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var parts = new List<string>();
        switch (version)
        {
            case Issue issue:
                parts.Add(Capitalized(EnumNames.ToName(issue.Status)));
                parts.Add(Capitalized(EnumNames.ToName(issue.Priority)));
                if (issue.Labels.Count > 0)
                {
                    parts.Add("Labels: " + string.Join(", ", issue.Labels));
                }

                break;
            case TaskItem task:
                parts.Add(task.IsMilestone ? "Milestone" : "Task");
                parts.Add(task.Done ? "Done" : "Not done");
                if (task.Due is { } due)
                {
                    parts.Add("Due " + due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                }

                parts.Add(Capitalized(EnumNames.ToName(task.Priority)));
                break;
        }

        if (version.Tags.Count > 0)
        {
            parts.Add("Tags: " + string.Join(", ", version.Tags));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>"1 version", "12 versions".</summary>
    public static string Count(int versions) => ItemTexts.Plural(versions, "version");

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..].Replace('-', ' ');
}
