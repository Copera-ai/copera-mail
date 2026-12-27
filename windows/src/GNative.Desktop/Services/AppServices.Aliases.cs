using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;

namespace GNative.Desktop.Services;

/// <summary>
/// "Send mail as" aliases. Gmail's IMAP cannot list the addresses a user verified under Settings, Accounts, Send mail as, so the user
/// enters them per account. A message sent from an alias carries it in <c>From:</c>; the SMTP envelope sender stays the account address
/// (Gmail authenticates that one and rewrites <c>From:</c> itself when the alias is not verified). Same rules as the Mac (AppServices+Aliases.swift).
/// </summary>
public sealed partial class AppServices
{
    /// <summary>The account's alias addresses in the order the user entered them. The account's own address is not included.</summary>
    public async Task<IReadOnlyList<EmailAddress>> AliasesAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _store.GetAliasesAsync(account, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>
    /// Replaces the account's aliases. Entries are trimmed; blank ones, repeats and the account's own address are dropped; an entry that is
    /// not an email address (no single "@", text on both sides, no spaces) throws <see cref="AppServicesErrorKind.InvalidAlias"/> and nothing is saved.
    /// </summary>
    public async Task SetAliasesAsync(IReadOnlyList<EmailAddress> aliases, AccountId account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        var record = await _store.GetAccountAsync(account, cancellationToken).ConfigureAwait(false)
            ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        var cleaned = new List<EmailAddress>();
        foreach (var alias in aliases)
        {
            var address = alias.Email.Trim();
            if (address.Length == 0)
            {
                continue;
            }

            if (!IsPlausibleAddress(address))
            {
                throw new AppServicesException(AppServicesErrorKind.InvalidAlias);
            }

            if (string.Equals(address, record.Email, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = alias.Name?.Trim();
            cleaned.Add(new EmailAddress(address, string.IsNullOrEmpty(name) ? null : name));
        }

        await _store.SetAliasesAsync(account, cleaned, cancellationToken).ConfigureAwait(false);
        Hub.Publish([account]);
    }

    internal static bool IsPlausibleAddress(string address)
    {
        var parts = address.Split('@');
        if (parts.Length != 2 || parts[0].Length == 0 || !parts[1].Contains('.', StringComparison.Ordinal) || parts[1].StartsWith('.') || parts[1].EndsWith('.'))
        {
            return false;
        }

        return !address.Any(character => char.IsWhiteSpace(character) || character is '<' or '>' or ',');
    }

    /// <summary>The addresses the account can send from: its own address, then its aliases.</summary>
    public async Task<IReadOnlyList<SenderAddress>> SenderAddressesAsync(AccountId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Account(id) is not { } account)
        {
            return [];
        }

        var aliases = await AliasesAsync(id, cancellationToken).ConfigureAwait(false);
        return [new SenderAddress(account.Email, null, false), .. aliases.Select(alias => new SenderAddress(alias.Email, alias.Name, true))];
    }

    /// <summary>
    /// The <c>From:</c> a message may carry: the account's address or one of its aliases (compared without case); anything else becomes the
    /// account's own address, so a stale composer choice never sends from an address Gmail would refuse.
    /// </summary>
    internal async Task<Mailbox> AllowedSenderAsync(Mailbox requested, AccountId id, CancellationToken cancellationToken)
    {
        if (Account(id) is not { } account)
        {
            return requested;
        }

        if (string.Equals(requested.Address, account.Email, StringComparison.OrdinalIgnoreCase))
        {
            return requested;
        }

        var alias = (await AliasesAsync(id, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(item => string.Equals(item.Email, requested.Address, StringComparison.OrdinalIgnoreCase));
        return alias is not null
            ? new Mailbox(requested.Name ?? alias.Name ?? string.Empty, alias.Email)
            : new Mailbox(requested.Name ?? string.Empty, account.Email);
    }
}
