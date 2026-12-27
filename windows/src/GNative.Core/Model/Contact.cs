namespace GNative.Core.Model;

/// <summary>An autocomplete candidate harvested from message headers; a higher <see cref="Score"/> is better.</summary>
public sealed record ContactSuggestion(string? Name, string Email, long Score);
