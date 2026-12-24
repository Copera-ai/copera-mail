using GNative.Core.Auth;
using GNative.Core.Avatar;
using GNative.Core.Gmail;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Push;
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

    public required ITokenStore TokenStore { get; init; }

    public required OAuthClient OAuthClient { get; init; }

    public required DomainPreferences Preferences { get; init; }

    /// <summary>Runs the Google sign-in (the browser included). <c>loginHint</c> pre-fills the address when reconnecting.</summary>
    public required Func<string?, CancellationToken, Task<SignInResult>> SignIn { get; init; }

    /// <summary>The HTTP client of the token refresh and the Gmail calls (one per process).</summary>
    public HttpClient Http { get; init; } = GmailClient.CreateHttpClient();

    /// <summary>Builds the Gmail client of an account.</summary>
    public Func<Account, IAccessTokenProvider, HttpClient, GmailClient> MakeClient { get; init; } =
        static (_, tokens, http) => new GmailClient(tokens, http);

    public IAccountColors Colors { get; init; } = new NoAccountColors();

    public INotificationCenter NotificationCenter { get; init; } = new NoNotifications();

    /// <summary>Copies a sign-in code (the "Copy Code" button of a notification).</summary>
    public Action<string> CopyText { get; init; } = static _ => { };

    public IBadgeSink Badge { get; init; } = new NoBadge();

    public SyncConfig SyncConfig { get; init; } = new();

    public SyncClock Clock { get; init; } = SyncClock.System;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    public IPushTransport? PushTransport { get; init; }

    public PushConfig PushConfig { get; init; } = new();

    public string DeviceId { get; init; } = "unknown-device";

    /// <summary>Network and wake notifications (reconnect push, sync now). Null in tests.</summary>
    public SystemEventSource? SystemEvents { get; init; }

    /// <summary>
    /// "Syncing…" in the footer is dropped when the account has shown no sign of life (a status or a count) for this long, whatever the
    /// engine says: a stuck cycle can never keep the footer on for good.
    /// </summary>
    public TimeSpan SyncStaleAfter { get; init; } = TimeSpan.FromSeconds(180);

    /// <summary>Contact photos and sender logos the sync forwards (null downloads none).</summary>
    public IAvatarIngest? Avatars { get; init; }

    /// <summary>The focus filter: notifications of an account it hides do not post.</summary>
    public Func<AccountId, bool> FocusAllows { get; init; } = static _ => true;

    public SignInLinks SignInLinks { get; init; } = new();

    /// <summary>The conversation open in the window, if any (its notifications are not worth posting while it is in front).</summary>
    public Func<bool> IsAppActive { get; init; } = static () => false;
}
