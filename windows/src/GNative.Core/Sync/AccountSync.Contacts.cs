using GNative.Core.Avatar;
using GNative.Core.Gmail;
using GNative.Core.Model;
using AvatarContactPhoto = GNative.Core.Avatar.ContactPhoto;
using GmailContact = GNative.Core.Gmail.Contact;
using StoredContact = GNative.Core.Model.Contact;

namespace GNative.Core.Sync;

public sealed partial class AccountSync
{
    private Task _avatarChain = Task.CompletedTask;

    // MARK: Contacts (People API)

    /// <summary>
    /// Saved contacts and "other contacts", replaced wholesale. A missing scope or a People API failure never fails the mail cycle.
    /// The contact photos then go to the avatar layer.
    /// </summary>
    internal async Task SyncContactsAsync(CancellationToken cancellationToken)
    {
        var changed = false;
        var photos = new List<AvatarContactPhoto>();
        foreach (var source in new[] { ContactSource.Contacts, ContactSource.OtherContacts })
        {
            try
            {
                var contacts = new List<StoredContact>();
                string? token = null;
                string? syncToken = null;
                do
                {
                    var page = source == ContactSource.Contacts
                        ? await Client.ListConnectionsAsync(pageToken: token, cancellationToken: cancellationToken).ConfigureAwait(false)
                        : await Client.ListOtherContactsAsync(pageToken: token, cancellationToken: cancellationToken).ConfigureAwait(false);
                    contacts.AddRange(page.Contacts.Select(contact => ToContact(contact, source)));
                    token = page.NextPageToken;
                    syncToken = page.NextSyncToken ?? syncToken;
                }
                while (token is not null);

                await Store.ReplaceContactsAsync(AccountId, source, contacts, syncToken, Clock.Now(), cancellationToken).ConfigureAwait(false);
                photos.AddRange(contacts.Where(contact => contact.PhotoUrl is not null)
                    .SelectMany(contact => contact.Emails.Select(email => new AvatarContactPhoto(email, contact.PhotoUrl!))));
                changed = true;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // A missing scope or a People API failure: the other source and the mail cycle go on.
                Log("contacts failed: " + SyncFailure.LogText(error));
            }
        }

        if (changed)
        {
            Emit(new SyncEventKind.ContactsChanged());
        }

        if (photos.Count > 0 && _avatars is { } avatars)
        {
            QueueAvatarWork(token => avatars.IngestContactPhotosAsync(photos, token));
        }
    }

    private static StoredContact ToContact(GmailContact remote, ContactSource source) =>
        new(
            remote.ResourceName,
            source,
            displayName: remote.Names is { Count: > 0 } names ? names[0].DisplayName : null,
            photoUrl: remote.Photos is { Count: > 0 } photos ? photos[0].Url : null,
            emails: (remote.EmailAddresses ?? []).Select(email => email.Value).OfType<string>().ToValueList());

    // MARK: Push watch

    /// <summary><c>users.watch</c> once a day (it lasts about a week), when push is configured. A failure retries on the next cycle, no sooner than a minute later.</summary>
    internal async Task RenewWatchIfNeededAsync(CancellationToken cancellationToken)
    {
        if (Config.WatchTopic is not { } topic)
        {
            return;
        }

        var now = Clock.Now();
        lock (_gate)
        {
            if (_lastWatch is { } last && now - last < Config.WatchRenewInterval)
            {
                return;
            }

            if (_lastWatchAttempt is { } attempt && now - attempt < TimeSpan.FromSeconds(60))
            {
                return;
            }

            _lastWatchAttempt = now;
        }

        var request = new WatchRequest { TopicName = topic, LabelIds = [SystemLabel.Inbox] };
        if (await BestEffort.TryAsync(() => Client.WatchAsync(request, cancellationToken)).ConfigureAwait(false) is not null)
        {
            lock (_gate)
            {
                _lastWatch = now;
            }
        }
    }

    // MARK: Avatars

    private Task AvatarChain()
    {
        lock (_gate)
        {
            return _avatarChain;
        }
    }

    /// <summary>Waits until the queued avatar downloads are done (for tests).</summary>
    internal Task DrainAvatarWorkAsync() => AvatarChain();

    /// <summary>The senders of what was just stored: BIMI logos and domain icons are fetched for them, in the background.</summary>
    private void QueueSenderRefresh(HashSet<string> addresses)
    {
        if (addresses.Count == 0 || _avatars is not { } avatars)
        {
            return;
        }

        var list = addresses.Select(address => address.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).ToList();
        QueueAvatarWork(token => avatars.RefreshSendersAsync(list, token));
    }

    /// <summary>Runs avatar downloads one after another, off the cycle: they never fail it and never delay it.</summary>
    private void QueueAvatarWork(Func<CancellationToken, Task<AvatarsUpdated>> work)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _avatarChain = RunAfterAsync(_avatarChain, work);
        }
    }

    private async Task RunAfterAsync(Task previous, Func<CancellationToken, Task<AvatarsUpdated>> work)
    {
        await previous.ConfigureAwait(false);
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var updated = await work(_stop.Token).ConfigureAwait(false);
            if (!updated.IsEmpty)
            {
                Emit(new SyncEventKind.AvatarsChanged(updated.Addresses.ToValueList()));
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
#pragma warning disable CA1031 // Avatars are decoration: whatever goes wrong in them is logged (kind only) and dropped.
        catch (Exception error)
#pragma warning restore CA1031
        {
            Log("avatars failed: " + SyncFailure.LogText(error));
        }
    }
}
