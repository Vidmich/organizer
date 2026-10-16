namespace Organizer.Core.Model;

/// <summary>
/// A project the user put away: listed by name and archive time (see
/// <see cref="Storage.ProjectRegistry"/>), never loaded, and hidden from the tree, search and the
/// MCP server until it is unarchived. Its folder stays where it is.
/// </summary>
public sealed record ArchivedProject(string Name, string Path, DateTimeOffset ArchivedAt)
{
    public override string ToString() => Name;
}
