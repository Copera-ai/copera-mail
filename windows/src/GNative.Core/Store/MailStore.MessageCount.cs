using GNative.Core.Mail;

namespace GNative.Core.Store;

public sealed partial class MailStore
{
    /// <summary>How many message headers of the account are kept locally (what "Downloaded" on the account page compares with the server's total).</summary>
    public Task<int> GetMessageCountAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync(db => (int)db.Scalar<long>("SELECT COUNT(*) FROM messages WHERE account_id = ?", accountId.Value), cancellationToken);
}
