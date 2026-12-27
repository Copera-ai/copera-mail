using System.Diagnostics;
using System.Text.Json;
using GNative.Core.Accounts;
using GNative.Core.Imap;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Smtp;
using GNative.Core.Store;
using GNative.Core.Sync;

// Probe for the Gmail IMAP/SMTP engine: `imap|smtp|sync|structure <email> [--seconds N] [--no-backfill] [--send-self]`.
// It prints counts and timings only: never a password, an address, a subject or a body.
// Passwords come from ~/workspace/.secrets/gnative-test-app-passwords.json. Anything that writes to the mailbox (--send-self, and the
// clean-up it needs) runs only for accounts in the `accounts` list of ~/.config/gnative/test-accounts.toml.
return await Probe.RunAsync(args);

internal static class Probe
{
    private static bool Revocation { get; set; } = true;

    private static readonly TimeSpan CommandDeadline = TimeSpan.FromSeconds(90);

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("imap" or "smtp" or "sync" or "structure"))
        {
            Console.Error.WriteLine("usage: probe imap|smtp|sync <email> [--seconds N] [--no-backfill] [--send-self]");
            return 2;
        }

        var email = args[1].Trim().ToLowerInvariant();
        var password = ReadPassword(email);
        if (password is null)
        {
            Console.Error.WriteLine("no password for that account in the secrets file");
            return 2;
        }

        var allowed = TestAccountAllowlist.Load()?.Allows(email) ?? false;
        Console.WriteLine($"account: {(allowed ? "write-allowlisted" : "read-only")}");
        var seconds = IntOption(args, "--seconds", 60);
        var backfill = !args.Contains("--no-backfill");
        var sendSelf = args.Contains("--send-self");
        // The Mac sandbox cannot always reach the OCSP responders; the flag is for that and nothing else.
        Revocation = !args.Contains("--no-revocation-check");
        if (sendSelf && !allowed)
        {
            Console.Error.WriteLine("--send-self refused: the account is not in the write allowlist");
            return 2;
        }

        try
        {
            using var overall = new CancellationTokenSource(args[0] == "sync" ? TimeSpan.FromSeconds(seconds + 90) : CommandDeadline);
            return args[0] switch
            {
                "imap" => await ImapAsync(email, password, overall.Token),
                "smtp" => await SmtpAsync(email, password, overall.Token),
                "structure" => await StructureAsync(email, password, IntOption(args, "--count", 500), overall.Token),
                _ => await SyncAsync(email, password, TimeSpan.FromSeconds(seconds), backfill, sendSelf, IntOption(args, "--first-paint", 100), overall.Token),
            };
        }
        catch (Exception error) when (error is ImapException or SmtpException or OperationCanceledException or IOException)
        {
            // Only the kind: server text can carry addresses.
            Console.WriteLine($"failed: {error.GetType().Name} {Kind(error)} inner {error.InnerException?.GetType().Name} {error.InnerException?.InnerException?.GetType().Name}{TlsDetail(error)}");
            return 1;
        }
    }

    // The TLS layer's own message names the certificate problem (it holds host names and chain flags, never account data).
    private static string TlsDetail(Exception error) =>
        error.InnerException?.InnerException is System.Security.Authentication.AuthenticationException tls ? " tls: " + tls.Message[..Math.Min(tls.Message.Length, 160)] : string.Empty;

    private static string Kind(Exception error) => error switch
    {
        ImapException imap => imap.Kind.ToString(),
        SmtpException smtp => smtp.Kind.ToString(),
        _ => string.Empty,
    };

    private static async Task<int> ImapAsync(string email, string password, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        await using var server = new MailKitGmailServer(new ImapEndpoint(CheckRevocation: Revocation), email, () => password);
        var list = await server.ListMailboxesAsync(token);
        Console.WriteLine($"imap: login+list {clock.ElapsedMilliseconds} ms, mailboxes {list.Count}");
        var names = list.Where(entry => entry.Has("\\All")).Select(entry => entry.Name).FirstOrDefault() ?? "[Gmail]/All Mail";
        clock.Restart();
        var status = await server.SelectAsync(names, token);
        Console.WriteLine($"imap: select all-mail {clock.ElapsedMilliseconds} ms, messages {status.Exists}, uidnext {(status.UidNext is null ? "no" : "yes")}, modseq {(status.HighestModSeq is null ? "no" : "yes")}");
        clock.Restart();
        var uids = await server.SearchRawAsync(names, "in:inbox", token);
        Console.WriteLine($"imap: inbox search {clock.ElapsedMilliseconds} ms, matches {uids.Count}");
        var newest = uids.Order().TakeLast(20).ToList();
        clock.Restart();
        var headers = await server.FetchHeadersAsync(names, ImapUidRange.Compress(newest), token);
        Console.WriteLine($"imap: fetch headers {clock.ElapsedMilliseconds} ms, records {headers.Count}, with ids {headers.Count(item => item.GmMsgId is not null && item.GmThreadId is not null)}, with labels {headers.Count(item => item.Labels is { Count: > 0 })}");
        return 0;
    }

    // The newest All Mail headers fetched with BODYSTRUCTURE: counts only (how many came with a structure, how many are flagged).
    private static async Task<int> StructureAsync(string email, string password, int count, CancellationToken token)
    {
        await using var server = new MailKitGmailServer(new ImapEndpoint(CheckRevocation: Revocation), email, () => password);
        var clock = Stopwatch.StartNew();
        var status = await server.SelectAsync("[Gmail]/All Mail", token);
        var uids = await server.SearchRawAsync("[Gmail]/All Mail", "in:anywhere", token);
        var newest = uids.Order().TakeLast(count).ToList();
        var headers = await server.FetchHeadersAsync("[Gmail]/All Mail", ImapUidRange.Compress(newest), token);
        Console.WriteLine($"structure: {clock.ElapsedMilliseconds} ms, requested {newest.Count}, records {headers.Count}, with a structure {headers.Count(item => item.HasAttachments is not null)}, flagged {headers.Count(item => item.HasAttachments == true)}, mailbox size {status.Exists}");
        return 0;
    }

    private static async Task<int> SmtpAsync(string email, string password, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var submitter = new MailKitSubmitter(new SmtpEndpoint(CheckRevocation: Revocation), email, () => password);
        await submitter.VerifyAsync(token);
        Console.WriteLine($"smtp: login {clock.ElapsedMilliseconds} ms, ok");
        return 0;
    }

    private static async Task<int> SyncAsync(string email, string password, TimeSpan duration, bool backfill, bool sendSelf, int firstPaint, CancellationToken token)
    {
        var store = MailStore.InMemory();
        var account = new Account(email, "Probe", 0);
        await store.SaveAccountAsync(account, token);
        await using var server = new MailKitGmailServer(new ImapEndpoint(CheckRevocation: Revocation), email, () => password);
        var submitter = new MailKitSubmitter(new SmtpEndpoint(CheckRevocation: Revocation), email, () => password);
        var config = new SyncConfig { IdleEnabled = true, BackfillEnabled = backfill, FirstPaintCount = firstPaint };
        await using var sync = new AccountSync(account.Id, server, submitter, store, config);

        var clock = Stopwatch.StartNew();
        var paint = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inserted = new TaskCompletionSource<(long At, string Thread, int BodyChars)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var changes = 0;
        var syncing = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var reader = Task.Run(async () =>
        {
            await foreach (var syncEvent in sync.ReadEventsAsync(stop.Token))
            {
                switch (syncEvent.Kind)
                {
                    case SyncEventKind.ThreadsChanged:
                        changes++;
                        break;
                    case SyncEventKind.NewMessages news when news.Messages.Count > 0:
                        _ = inserted.TrySetResult((clock.ElapsedMilliseconds, news.Messages[0].ThreadId, news.Messages[0].BodyText.Length));
                        break;
                    case SyncEventKind.Status { Value: AccountSyncStatus.Syncing }:
                        syncing++;
                        break;
                    case SyncEventKind.Status { Value: AccountSyncStatus.Idle }:
                        _ = paint.TrySetResult(clock.ElapsedMilliseconds);
                        break;
                    case SyncEventKind.Status { Value: AccountSyncStatus.LoginExpired }:
                        _ = paint.TrySetException(new ImapException(ImapErrorKind.AuthenticationFailed));
                        break;
                    case SyncEventKind.Status { Value: AccountSyncStatus.Offline }:
                    case SyncEventKind.Status { Value: AccountSyncStatus.Failed }:
                        Console.WriteLine($"status: {syncEvent.Kind.GetType().Name} at {clock.ElapsedMilliseconds} ms");
                        break;
                    default:
                        break;
                }
            }
        }, stop.Token);

        sync.Start();
        var paintAt = await paint.Task.WaitAsync(TimeSpan.FromSeconds(60), token);
        var inbox = (await store.GetThreadsAsync(StoreMailbox.ForLabel(account.Id, SystemLabel.Inbox), 500, cancellationToken: token)).Threads;
        Console.WriteLine($"sync: first paint {paintAt} ms, inbox threads {inbox.Count}, with attachments {inbox.Count(thread => thread.HasAttachments)}, thread-change events {changes}");

        if (sendSelf)
        {
            // Earlier probe messages (a run that ended early leaves one) go to the Trash first.
            var stale = inbox.Where(thread => thread.Subject.StartsWith("gnative probe", StringComparison.Ordinal)).Select(thread => thread.Id).ToList();
            if (stale.Count > 0)
            {
                _ = await sync.TrashAsync(stale, token);
                Console.WriteLine($"sync: trashed {stale.Count} earlier probe message(s)");
            }

            // The message goes out through a separate submitter, so the engine learns of it only from the server (IDLE), as it would for mail from anyone.
            var message = new OutgoingMessage(new Mailbox(email))
            {
                To = [new Mailbox(email)],
                Subject = "gnative probe " + Guid.NewGuid().ToString("N")[..8],
                Html = "<p>Fictitious probe message. Your code is 482913.</p>",
            };
            var sentAt = clock.ElapsedMilliseconds;
            await submitter.SendAsync(email, [email], MessageBuilder.Build(message).Raw, token);
            Console.WriteLine($"sync: smtp send {clock.ElapsedMilliseconds - sentAt} ms");
            string? thread = null;
            try
            {
                var arrived = await inserted.Task.WaitAsync(TimeSpan.FromSeconds(60), token);
                thread = arrived.Thread;
                Console.WriteLine($"sync: idle insert {arrived.At - sentAt} ms after the send, body chars {arrived.BodyChars}");
            }
            catch (TimeoutException)
            {
                Console.WriteLine("sync: no insert event within 60 s; polling once");
                _ = await sync.SyncNowAsync(token);
                var polled = (await store.GetThreadsAsync(StoreMailbox.ForLabel(account.Id, SystemLabel.Inbox), cancellationToken: token)).Threads;
                thread = polled.FirstOrDefault(item => item.Subject.StartsWith("gnative probe", StringComparison.Ordinal))?.Id;
                Console.WriteLine($"sync: poll {(thread is null ? "did not see" : "saw")} the message");
            }

            if (thread is not null)
            {
                // Clean-up: the probe's own message goes to the Trash (the account is write-allowlisted).
                _ = await sync.TrashAsync([thread], token);
                await Task.Delay(TimeSpan.FromSeconds(4), token);
            }

            var left = (await store.GetThreadsAsync(StoreMailbox.ForLabel(account.Id, SystemLabel.Inbox), 500, cancellationToken: token)).Threads;
            Console.WriteLine($"sync: cleanup, inbox threads now {left.Count}");
        }

        var remaining = duration - clock.Elapsed;
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, token);
        }

        var total = (await store.GetThreadsAsync(StoreMailbox.AllMail(account.Id), 5000, cancellationToken: token)).Threads.Count;
        Console.WriteLine($"sync: done after {clock.ElapsedMilliseconds} ms, threads in store {total}, syncing events {syncing}, backfill {(backfill ? "on" : "off")}, status {sync.Status.GetType().Name}");
        await stop.CancelAsync();
        try
        {
            await reader;
        }
        catch (OperationCanceledException)
        {
            // The reader ends with the probe.
        }

        return 0;
    }

    private static string? ReadPassword(string email)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "workspace", ".secrets", "gnative-test-app-passwords.json");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var entry in document.RootElement.GetProperty("accounts").EnumerateObject())
            {
                if (string.Equals(entry.Name.Trim(), email, StringComparison.OrdinalIgnoreCase))
                {
                    return AppPasswordInput.Normalized(entry.Value.GetString() ?? string.Empty);
                }
            }
        }
        catch (Exception error) when (error is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static int IntOption(string[] args, string name, int fallback)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }
}
