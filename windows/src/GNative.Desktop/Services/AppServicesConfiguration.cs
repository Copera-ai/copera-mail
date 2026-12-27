using GNative.Core.Accounts;
using GNative.Core.Avatar;
using GNative.Core.Imap;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Smtp;
using GNative.Core.Store;
using GNative.Core.Sync;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Services;

/// <summary>
/// Everything <see cref="AppServices"/> touches outside itself, so tests replace each piece (AppServicesConfiguration.swift).
/// The live setup is built by <see cref="LiveServices"/>.
/// </summary>
public sealed class AppServicesConfiguration
{
    public required MailStore Store { get; init; }

    /// <summary>Where the app passwords live (DPAPI files in the app).</summary>
    public required IAppPasswordStore Credentials { get; init; }

    public required DomainPreferences Preferences { get; init; }

    /// <summary>The connector that verifies an app password and, through the persist callback, adds the account.</summary>
    public Func<LiveAccountConnector.Persist, IAccountConnector> MakeConnector { get; init; } = static persist => new LiveAccountConnector(persist);

    /// <summary>Builds the IMAP and SMTP sides of an account from its app password.</summary>
    public Func<Account, string, SyncConfig, IAvatarIngest?, AccountServices> MakeServices { get; init; } = CreateLiveServices;

    public IAccountColors Colors { get; init; } = new NoAccountColors();

    public INotificationCenter NotificationCenter { get; init; } = new NoNotifications();

    /// <summary>Copies a login code (the "Copy Code" button of a notification).</summary>
    public Action<string> CopyText { get; init; } = static _ => { };

    public IBadgeSink Badge { get; init; } = new NoBadge();

    public SyncConfig SyncConfig { get; init; } = new();

    public SyncClock Clock { get; init; } = SyncClock.System;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Network and wake notifications (reconnect, sync now). Null in tests.</summary>
    public SystemEventSource? SystemEvents { get; init; }

    /// <summary>
    /// "Syncing…" in the footer is dropped when the account has shown no sign of life (a status or a count) for this long, whatever the
    /// engine says: a stuck cycle can never keep the footer on for good.
    /// </summary>
    public TimeSpan SyncStaleAfter { get; init; } = TimeSpan.FromSeconds(180);

    /// <summary>Sender logos the sync forwards (null downloads none).</summary>
    public IAvatarIngest? Avatars { get; init; }

    /// <summary>The focus filter: notifications of an account it hides do not post.</summary>
    public Func<AccountId, bool> FocusAllows { get; init; } = static _ => true;

    /// <summary>The conversation open in the window, if any (its notifications are not worth posting while it is in front).</summary>
    public Func<bool> IsAppActive { get; init; } = static () => false;

    /// <summary>Gmail over IMAP (imap.gmail.com:993, one command and one IDLE connection) and SMTP (smtp.gmail.com:465).</summary>
    public static AccountServices CreateLiveServices(Account account, string password, SyncConfig config, IAvatarIngest? avatars)
    {
        ArgumentNullException.ThrowIfNull(account);
        var server = new MailKitGmailServer(new ImapEndpoint(), account.Email, () => password);
        var submitter = new MailKitSubmitter(new SmtpEndpoint(), account.Email, () => password);
        return new AccountServices(server, submitter, config, avatars);
    }
}
