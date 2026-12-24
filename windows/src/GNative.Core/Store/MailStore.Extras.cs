using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

public sealed partial class MailStore
{
    // MARK: Signatures

    public Task SaveSignatureAsync(Signature signature, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signature);
        return WriteAsync(
            db => db.Execute(
                """
                INSERT INTO signatures (id, name, body_html, position) VALUES (?, ?, ?, ?)
                ON CONFLICT(id) DO UPDATE SET name = excluded.name, body_html = excluded.body_html, position = excluded.position
                """,
                signature.Id, signature.Name, signature.BodyHtml, signature.Position),
            cancellationToken);
    }

    public Task<IReadOnlyList<Signature>> GetSignaturesAsync(CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<Signature>>(
            db => [.. db.Query("SELECT * FROM signatures ORDER BY position, id")
                .Select(row => new Signature(row.String("name"), row.String("id"), row.String("body_html"), row.Int("position")))],
            cancellationToken);

    /// <summary>Deletes the signature and clears the assignments that pointed to it.</summary>
    public Task DeleteSignatureAsync(string id, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db =>
            {
                db.Execute("DELETE FROM signatures WHERE id = ?", id);
                db.Execute("UPDATE signature_assignments SET new_message_id = NULL WHERE new_message_id = ?", id);
                db.Execute("UPDATE signature_assignments SET reply_id = NULL WHERE reply_id = ?", id);
            },
            cancellationToken);

    public Task AssignAsync(SignatureAssignment assignment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, assignment.AccountId);
                db.Execute(
                    """
                    INSERT INTO signature_assignments (account_id, address, new_message_id, reply_id) VALUES (?, ?, ?, ?)
                    ON CONFLICT(account_id, address) DO UPDATE SET new_message_id = excluded.new_message_id, reply_id = excluded.reply_id
                    """,
                    assignment.AccountId.Value, assignment.Address, assignment.NewMessageSignatureId, assignment.ReplySignatureId);
            },
            cancellationToken);
    }

    public Task<SignatureAssignment?> GetSignatureAssignmentAsync(
        AccountId accountId, string address, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.QueryOne("SELECT * FROM signature_assignments WHERE account_id = ? AND address = ?", accountId.Value, address) is { } row
                ? new SignatureAssignment(accountId, row.String("address"), row.StringOrNull("new_message_id"), row.StringOrNull("reply_id"))
                : null,
            cancellationToken);

    // MARK: Templates

    public Task SaveTemplateAsync(Template template, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        return WriteAsync(
            db => db.Execute(
                """
                INSERT INTO templates (id, name, subject, body_html, to_json, cc_json, bcc_json, position) VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT(id) DO UPDATE SET name = excluded.name, subject = excluded.subject, body_html = excluded.body_html,
                    to_json = excluded.to_json, cc_json = excluded.cc_json, bcc_json = excluded.bcc_json, position = excluded.position
                """,
                template.Id, template.Name, template.Subject, template.BodyHtml,
                StoreJson.Encode(template.To), StoreJson.Encode(template.Cc), StoreJson.Encode(template.Bcc), template.Position),
            cancellationToken);
    }

    public Task<IReadOnlyList<Template>> GetTemplatesAsync(CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<Template>>(
            db => [.. db.Query("SELECT * FROM templates ORDER BY position, id").Select(row => new Template(
                row.String("name"),
                row.String("id"),
                row.StringOrNull("subject"),
                row.String("body_html"),
                StoreJson.DecodeAddresses(row.String("to_json")),
                StoreJson.DecodeAddresses(row.String("cc_json")),
                StoreJson.DecodeAddresses(row.String("bcc_json")),
                row.Int("position")))],
            cancellationToken);

    public Task DeleteTemplateAsync(string id, CancellationToken cancellationToken = default) =>
        WriteAsync(db => db.Execute("DELETE FROM templates WHERE id = ?", id), cancellationToken);

    // MARK: Snoozes

    public Task SaveSnoozeAsync(Snooze snooze, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snooze);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, snooze.AccountId);
                db.Execute(
                    """
                    INSERT OR REPLACE INTO snoozes (account_id, thread_id, until_at, created_at, restore_labels_json, operation_id, remote_label_id)
                    VALUES (?, ?, ?, ?, ?, ?, ?)
                    """,
                    snooze.AccountId.Value, snooze.ThreadId, Ms(snooze.Until), Ms(snooze.CreatedAt),
                    StoreJson.Encode(snooze.RestoreLabelIds), snooze.OperationId, snooze.RemoteLabelId);
            },
            cancellationToken);
    }

    public Task<Snooze?> GetSnoozeAsync(AccountId accountId, string threadId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.QueryOne("SELECT * FROM snoozes WHERE account_id = ? AND thread_id = ?", accountId.Value, threadId) is { } row
                ? SnoozeFrom(row)
                : null,
            cancellationToken);

    public Task<IReadOnlyList<Snooze>> GetSnoozesAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<Snooze>>(
            db => [.. db.Query("SELECT * FROM snoozes WHERE account_id = ? ORDER BY until_at, thread_id", accountId.Value).Select(SnoozeFrom)],
            cancellationToken);

    /// <summary>Snoozes whose time has come, across accounts, oldest first.</summary>
    public Task<IReadOnlyList<Snooze>> GetDueSnoozesAsync(DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<Snooze>>(
            db => [.. db.Query("SELECT * FROM snoozes WHERE until_at <= ? ORDER BY until_at, thread_id", Ms(now ?? DateTimeOffset.UtcNow)).Select(SnoozeFrom)],
            cancellationToken);

    public Task RemoveSnoozeAsync(AccountId accountId, string threadId, CancellationToken cancellationToken = default) =>
        WriteAsync(db => db.Execute("DELETE FROM snoozes WHERE account_id = ? AND thread_id = ?", accountId.Value, threadId), cancellationToken);

    private static Snooze SnoozeFrom(Row row) =>
        new(
            new AccountId(row.String("account_id")),
            row.String("thread_id"),
            Date(row.Int64("until_at")),
            Date(row.Int64("created_at")),
            StoreJson.DecodeStrings(row.String("restore_labels_json")),
            row.Int64OrNull("operation_id"),
            row.StringOrNull("remote_label_id"));

    // MARK: Pins

    public Task PinAsync(AccountId accountId, string threadId, DateTimeOffset? at = null, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                db.Execute(
                    "INSERT OR REPLACE INTO pins (account_id, thread_id, pinned_at) VALUES (?, ?, ?)",
                    accountId.Value, threadId, Ms(at ?? DateTimeOffset.UtcNow));
            },
            cancellationToken);

    public Task UnpinAsync(AccountId accountId, string threadId, CancellationToken cancellationToken = default) =>
        WriteAsync(db => db.Execute("DELETE FROM pins WHERE account_id = ? AND thread_id = ?", accountId.Value, threadId), cancellationToken);

    /// <summary>Pinned threads of the account, most recently pinned first.</summary>
    public Task<IReadOnlyList<Pin>> GetPinsAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<Pin>>(
            db => [.. db.Query("SELECT * FROM pins WHERE account_id = ? ORDER BY pinned_at DESC, thread_id", accountId.Value)
                .Select(row => new Pin(accountId, row.String("thread_id"), Date(row.Int64("pinned_at"))))],
            cancellationToken);

    public Task<bool> IsPinnedAsync(AccountId accountId, string threadId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.Exists("SELECT EXISTS (SELECT 1 FROM pins WHERE account_id = ? AND thread_id = ?)", accountId.Value, threadId),
            cancellationToken);
}
