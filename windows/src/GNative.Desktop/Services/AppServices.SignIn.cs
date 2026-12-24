using GNative.Core.Auth;
using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Desktop.Services;

public sealed partial class AppServices
{
    private (Guid Id, Task<SignInResult> Task, CancellationTokenSource Source)? _attempt;

    /// <summary>True while a Google sign-in waits for the browser.</summary>
    public bool IsSigningIn
    {
        get
        {
            lock (_gate)
            {
                return _attempt is not null;
            }
        }
    }

    /// <summary>
    /// Runs the Google sign-in and starts syncing the new account, with a colour from the palette. Signing in with an address that is already
    /// here reconnects that account instead of adding a second one. Throws <see cref="OperationCanceledException"/> (or an
    /// <see cref="AuthException"/> of kind Cancelled) when the user cancels, and <c>TimedOut</c> when the browser never came back.
    /// </summary>
    public async Task<Account> AddAccountAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunSignInAsync(null, cancellationToken).ConfigureAwait(false);
        var key = AccountKey.Normalize(result.Email);
        var authenticator = AccountAuthenticator.Enroll(result, _configuration.OAuthClient, _configuration.TokenStore, _configuration.Http);
        Account account;
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = OrderedAccounts().FirstOrDefault(candidate => AccountKey.Normalize(candidate.Email) == key);
            if (existing is not null)
            {
                lock (_gate)
                {
                    _ = _progress.Remove(existing.Id);
                }

                await BeginAsync(existing, authenticator, cancellationToken).ConfigureAwait(false);
                account = existing;
            }
            else
            {
                account = new Account(key, DisplayName(key), OrderedAccounts().Count);
                await _store.SaveAccountAsync(account, cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    _accounts = [.. _accounts, account];
                }

                _preferences.AccountOrder = OrderedAccounts().Select(candidate => candidate.Id).ToList();
                _configuration.Colors.Assign(account.Id);
                await BeginAsync(account, authenticator, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _ = _lifecycle.Release();
        }

        Hub.Publish([account.Id]);
        return account;
    }

    /// <summary>Signs in again for an account whose login expired. The address must match.</summary>
    public async Task ReauthenticateAsync(AccountId id, CancellationToken cancellationToken = default)
    {
        var account = Account(id) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        var result = await RunSignInAsync(account.Email, cancellationToken).ConfigureAwait(false);
        if (AccountKey.Normalize(result.Email) != AccountKey.Normalize(account.Email))
        {
            throw new AppServicesException(AppServicesErrorKind.WrongAccount);
        }

        var authenticator = AccountAuthenticator.Enroll(result, _configuration.OAuthClient, _configuration.TokenStore, _configuration.Http);
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                _ = _statuses.Remove(id);
            }

            await BeginAsync(account, authenticator, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = _lifecycle.Release();
        }

        Hub.Publish([id]);
    }

    /// <summary>"Cancel" while waiting for Google: stops the loopback server and the pending sign-in at once.</summary>
    public void CancelSignIn()
    {
        CancellationTokenSource? source;
        lock (_gate)
        {
            source = _attempt?.Source;
        }

        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The attempt ended just now: there is nothing left to cancel.
        }
    }

    /// <summary>
    /// Runs one Google sign-in. A new attempt first cancels the pending one and waits until its loopback server is closed, so there are
    /// never two servers.
    /// </summary>
    private async Task<SignInResult> RunSignInAsync(string? loginHint, CancellationToken cancellationToken)
    {
        while (true)
        {
            (Guid Id, Task<SignInResult> Task, CancellationTokenSource Source)? pending;
            lock (_gate)
            {
                pending = _attempt;
            }

            if (pending is null)
            {
                break;
            }

            await pending.Value.Source.CancelAsync().ConfigureAwait(false);
            try
            {
                _ = await pending.Value.Task.ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or AuthException)
            {
                // The old attempt ended the way a cancelled one does.
            }

            lock (_gate)
            {
                if (_attempt?.Id == pending.Value.Id)
                {
                    _attempt = null;
                }
            }
        }

        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var id = Guid.NewGuid();
        var task = Task.Run(() => _configuration.SignIn(loginHint, source.Token), CancellationToken.None);
        lock (_gate)
        {
            _attempt = (id, task, source);
        }

        try
        {
            return await task.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (_attempt?.Id == id)
                {
                    _attempt = null;
                    _configuration.SignInLinks.Clear();
                }
            }
        }
    }

    internal static string DisplayName(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        var local = at >= 0 ? email[..at] : email;
        return local.Length == 0 ? local : char.ToUpperInvariant(local[0]) + local[1..];
    }
}
