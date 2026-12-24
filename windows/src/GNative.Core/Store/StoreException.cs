using GNative.Core.Mail;

namespace GNative.Core.Store;

public enum StoreErrorKind
{
    AccountNotFound,
    NotFound,
    InvalidState,
    BlobIo,
}

/// <summary>Typed errors of the store (the Swift <c>StoreError</c> cases). <see cref="Detail"/> is the account id, the missing thing or the reason.</summary>
public sealed class StoreException : Exception
{
    public StoreException(StoreErrorKind kind, string detail)
        : base($"{kind}: {detail}")
    {
        Kind = kind;
        Detail = detail;
    }

    public StoreErrorKind Kind { get; }

    public string Detail { get; }

    public static StoreException AccountNotFound(AccountId id) => new(StoreErrorKind.AccountNotFound, id.Value);

    public static StoreException NotFound(string what) => new(StoreErrorKind.NotFound, what);

    public static StoreException InvalidState(string reason) => new(StoreErrorKind.InvalidState, reason);

    public static StoreException BlobIo(string reason) => new(StoreErrorKind.BlobIo, reason);
}
