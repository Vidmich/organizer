using Organizer.Core.Model;

namespace Organizer.App.Services;

/// <summary>Segoe Fluent Icons glyphs for tree nodes and pages.</summary>
public static class TreeGlyphs
{
    public const string Project = "\uE8B7";        // Folder
    public const string DefaultProject = "\uE8F1"; // Library (the built-in "No project")
    public const string Issues = "\uE7BA";         // Warning
    public const string Tasks = "\uE73A";          // CheckboxComposite
    public const string Notes = "\uE70B";          // Edit
    public const string IssueOpen = "\uE7BA";      // Warning
    public const string IssueClosed = "\uE73E";    // CheckMark
    public const string TaskOpen = "\uE739";       // Checkbox
    public const string TaskDone = "\uE73A";       // CheckboxComposite
    public const string Milestone = "\uE7C1";      // Flag
    public const string Note = "\uE8A5";           // Document
    public const string NoteFolder = "\uE8B7";     // Folder (a sub-folder of a notes list)
    public const string NewItem = "\uE710";        // Add (placeholder under an empty list)
    public const string Settings = "\uE713";       // Setting
    public const string Home = "\uE80F";           // Home
    public const string Archive = "\uE7B8";        // Package ("Archived Projects" and its page)

    public static string ForList(ListType type) => type switch
    {
        ListType.Issues => Issues,
        ListType.Tasks => Tasks,
        _ => Notes,
    };

    public static string ForItem(Item item) => item switch
    {
        Issue issue => issue.IsClosed ? IssueClosed : IssueOpen,
        TaskItem { IsMilestone: true } => Milestone,
        TaskItem task => task.Done ? TaskDone : TaskOpen,
        _ => Note,
    };
}
