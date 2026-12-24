namespace GNative.Core.Model;

/// <summary>A mailbox: an address with an optional display name.</summary>
public sealed record EmailAddress(string Email, string? Name = null);
