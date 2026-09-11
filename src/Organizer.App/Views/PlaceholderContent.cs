namespace Organizer.App.Views;

/// <summary>What <see cref="PlaceholderPage"/> shows until the real page for a target exists.</summary>
public sealed record PlaceholderContent(string Glyph, string Title, string Subtitle, string Note);
