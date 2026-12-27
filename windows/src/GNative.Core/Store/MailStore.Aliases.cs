using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

public sealed partial class MailStore
{
    /// <summary>The account's "Send mail as" addresses, in the order the user entered them (the account's own address is not among them).</summary>
    public Task<IReadOnlyList<EmailAddress>> GetAliasesAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<EmailAddress>>(
            db => [.. db.Query("SELECT address, name FROM account_aliases WHERE account_id = ? ORDER BY position", accountId.Value)
                .Select(row => new EmailAddress(row.String("address"), row.StringOrNull("name")))],
            cancellationToken);

    /// <summary>Replaces the account's alias list. Blank and repeated addresses are dropped (addresses compare without case).</summary>
    public Task SetAliasesAsync(AccountId accountId, IReadOnlyList<EmailAddress> aliases, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                db.Execute("DELETE FROM account_aliases WHERE account_id = ?", accountId.Value);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var alias in aliases)
                {
                    var address = alias.Email.Trim();
                    if (address.Length == 0 || !seen.Add(address.ToLowerInvariant()))
                    {
                        continue;
                    }

                    var name = alias.Name?.Trim();
                    db.Execute(
                        "INSERT INTO account_aliases (account_id, address, name, position) VALUES (?, ?, ?, ?)",
                        accountId.Value, address, string.IsNullOrEmpty(name) ? null : name, seen.Count);
                }
            },
            cancellationToken);
    }
}
