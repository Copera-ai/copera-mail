using GNative.Core.Avatar;
using GNative.Core.Model;

namespace GNative.Core.Sync;

public sealed partial class AccountSync
{
    private Task _avatarChain = Task.CompletedTask;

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
