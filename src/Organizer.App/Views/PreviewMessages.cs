using System.Text.Json.Serialization;

namespace Organizer.App.Views;

/// <summary>Pushed to the page: a document plus the token the page must echo with its edits.</summary>
internal sealed record DocumentMessage(string Html, string Source, bool FromEditor, int Token);

/// <summary>Pushed to the page whenever the way it behaves changes.</summary>
internal sealed record ModeMessage(bool Hybrid, bool Editable, bool SpellCheck);

/// <summary>Received from the page: the whole body after a hybrid edit; <see cref="Commit"/> when the block was left.</summary>
internal sealed record EditMessage(int Token, string Text, bool Commit);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DocumentMessage))]
[JsonSerializable(typeof(ModeMessage))]
[JsonSerializable(typeof(EditMessage))]
internal sealed partial class PreviewJsonContext : JsonSerializerContext;
