namespace Organizer.Core.History;

/// <summary>
/// Who is making the changes on the current async flow, for the history entries they produce.
/// The app needs nothing (its changes count as <see cref="HistorySource.App"/>); the MCP server
/// wraps each tool call in <c>using (HistoryContext.Use(HistorySource.Mcp))</c>. Changes picked up
/// from disk are recorded as <see cref="HistorySource.Outside"/> by the store itself.
/// </summary>
public static class HistoryContext
{
    private static readonly AsyncLocal<Scope?> Current = new();

    public static HistorySource Source => Current.Value?.Source ?? HistorySource.App;

    /// <summary><see cref="HistoryKind.Edited"/>, or <see cref="HistoryKind.Restored"/> while a version is brought back.</summary>
    public static HistoryKind EditKind => Current.Value?.EditKind ?? HistoryKind.Edited;

    /// <summary>Sets the source (and the kind of the edits) until the returned scope is disposed.</summary>
    public static IDisposable Use(HistorySource source, HistoryKind editKind = HistoryKind.Edited)
    {
        var scope = new Scope(source, editKind, Current.Value);
        Current.Value = scope;
        return scope;
    }

    private sealed class Scope(HistorySource source, HistoryKind editKind, Scope? previous) : IDisposable
    {
        public HistorySource Source { get; } = source;

        public HistoryKind EditKind { get; } = editKind;

        public void Dispose() => Current.Value = previous;
    }
}
