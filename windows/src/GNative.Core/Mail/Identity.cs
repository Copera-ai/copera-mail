namespace GNative.Core.Mail;

/// <summary>Stable id of an account (never its position in the rail, never its email address).</summary>
public readonly record struct AccountId(string Value) : IComparable<AccountId>
{
    /// <summary>A fresh random identifier (a GUID string, never derived from the address).</summary>
    public static AccountId Generate() => new(Guid.NewGuid().ToString("D").ToUpperInvariant());

    public int CompareTo(AccountId other) => string.CompareOrdinal(Value, other.Value);

    public static bool operator <(AccountId left, AccountId right) => left.CompareTo(right) < 0;

    public static bool operator >(AccountId left, AccountId right) => left.CompareTo(right) > 0;

    public static bool operator <=(AccountId left, AccountId right) => left.CompareTo(right) <= 0;

    public static bool operator >=(AccountId left, AccountId right) => left.CompareTo(right) >= 0;

    public override string ToString() => Value;
}

/// <summary>A conversation, by stable id: the account plus the thread id (HANDOFF: selection is never by position).</summary>
public readonly record struct ThreadKey(AccountId Account, string ThreadId);
