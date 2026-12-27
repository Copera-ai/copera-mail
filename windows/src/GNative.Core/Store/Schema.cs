using Microsoft.Data.Sqlite;

namespace GNative.Core.Store;

/// <summary>
/// The schema of <c>mail.sqlite</c>: the same SQL as the Mac app's <c>Schema.swift</c> (one fresh version, no migrations), so the
/// two engines read each other's file. <see cref="Version"/> is stored in <c>PRAGMA user_version</c>; <c>MailStore.Open</c> deletes a
/// database whose version differs (the file of an older build) and creates a new one. The GRDB <c>v1</c> migration row is kept so
/// the Mac engine accepts the file.
///
/// Conventions: dates are Unix milliseconds; <c>messages.id</c> / <c>threads.id</c> are the lowercase hex of Gmail's X-GM-MSGID /
/// X-GM-THRID and are unique only within an account; big tables have an integer <c>pk</c> (FTS uses <c>messages.pk</c> as rowid);
/// everything hangs off <c>accounts</c> with ON DELETE CASCADE. <c>message_labels</c> has no FK to <c>labels</c> (a message can cite
/// an IMAP label the LIST has not returned yet). <c>thread_labels</c> is derived and rebuilt by the store.
/// </summary>
internal static class Schema
{
    /// <summary>Stored in <c>PRAGMA user_version</c>.</summary>
    public const int Version = 3;

    public const string CurrentVersion = "v1";

    /// <summary>Added after v1 shipped: a plain additive table, so <see cref="Version"/> stays and no cache is discarded.</summary>
    public const string MailboxCountsMigration = "v2-mailbox-counts";

    public static void Migrate(Db db)
    {
        db.Execute("CREATE TABLE IF NOT EXISTS grdb_migrations (identifier TEXT NOT NULL PRIMARY KEY)");
        if (!db.Exists("SELECT EXISTS (SELECT 1 FROM grdb_migrations WHERE identifier = ?)", CurrentVersion))
        {
            db.Execute("BEGIN IMMEDIATE");
            try
            {
                foreach (var script in new[] { Core, BlobsAndDrafts, JournalAndSearch, Contacts, Extras })
                {
                    RunScript(db.Connection, script);
                }

                db.Execute("INSERT INTO grdb_migrations (identifier) VALUES (?)", CurrentVersion);
                db.Execute("PRAGMA user_version = " + Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
                db.Execute("COMMIT");
            }
            catch
            {
                db.Execute("ROLLBACK");
                throw;
            }
        }

        if (db.Exists("SELECT EXISTS (SELECT 1 FROM grdb_migrations WHERE identifier = ?)", MailboxCountsMigration))
        {
            return;
        }

        db.Execute("BEGIN IMMEDIATE");
        try
        {
            RunScript(db.Connection, MailboxCounts);
            db.Execute("INSERT INTO grdb_migrations (identifier) VALUES (?)", MailboxCountsMigration);
            db.Execute("COMMIT");
        }
        catch
        {
            db.Execute("ROLLBACK");
            throw;
        }
    }

    /// <summary>The server's MESSAGES / UNSEEN of each mailbox and label (IMAP STATUS), kept adjusted by local edits until the next answer.</summary>
    private const string MailboxCounts = """
        CREATE TABLE IF NOT EXISTS mailbox_counts (
            account_id TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            label_id   TEXT    NOT NULL,
            messages   INTEGER NOT NULL DEFAULT 0,
            unread     INTEGER NOT NULL DEFAULT 0,
            updated_at INTEGER NOT NULL,
            PRIMARY KEY (account_id, label_id)
        ) WITHOUT ROWID;
        """;

    private static void RunScript(SqliteConnection connection, string script)
    {
        using var command = connection.CreateCommand();
        command.CommandText = script;
        command.ExecuteNonQuery();
    }

    private const string Core = """
        CREATE TABLE accounts (
            id         TEXT    PRIMARY KEY,
            email      TEXT    NOT NULL COLLATE NOCASE UNIQUE,
            name       TEXT    NOT NULL,
            provider   TEXT    NOT NULL DEFAULT 'gmail_app_password' CHECK (provider IN ('gmail_app_password')),
            position   INTEGER NOT NULL DEFAULT 0,
            created_at INTEGER NOT NULL
        );

        -- IMAP cursor of each synced mailbox (INBOX, [Gmail]/All Mail, Trash, Spam...).
        CREATE TABLE mailbox_sync_state (
            account_id        TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            mailbox           TEXT    NOT NULL,
            uidvalidity       INTEGER,
            uidnext           INTEGER,
            highestmodseq     INTEGER,
            backfill_low_uid  INTEGER,
            updated_at        INTEGER NOT NULL,
            PRIMARY KEY (account_id, mailbox)
        ) WITHOUT ROWID;

        CREATE TABLE labels (
            account_id              TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            id                      TEXT NOT NULL,
            name                    TEXT NOT NULL,
            kind                    TEXT NOT NULL CHECK (kind IN ('system', 'user')),
            system_role             TEXT CHECK (system_role IN ('inbox', 'sent', 'drafts', 'trash', 'spam', 'starred', 'important', 'all')),
            color_background        TEXT,
            color_text              TEXT,
            list_visibility         TEXT NOT NULL DEFAULT 'show'
                                         CHECK (list_visibility IN ('show', 'show_if_unread', 'hide')),
            message_list_visibility TEXT NOT NULL DEFAULT 'show'
                                         CHECK (message_list_visibility IN ('show', 'hide')),
            PRIMARY KEY (account_id, id)
        ) WITHOUT ROWID;

        CREATE TABLE threads (
            pk                INTEGER PRIMARY KEY,
            account_id        TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            id                TEXT    NOT NULL,
            subject           TEXT    NOT NULL DEFAULT '',
            snippet           TEXT    NOT NULL DEFAULT '',
            first_date        INTEGER NOT NULL DEFAULT 0,
            last_date         INTEGER NOT NULL DEFAULT 0,
            message_count     INTEGER NOT NULL DEFAULT 0,
            participants_json TEXT    NOT NULL DEFAULT '[]',
            has_attachments   INTEGER NOT NULL DEFAULT 0,
            UNIQUE (account_id, id)
        );
        CREATE INDEX threads_by_date ON threads (account_id, last_date DESC, pk DESC);

        CREATE TABLE messages (
            pk              INTEGER PRIMARY KEY,
            account_id      TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            id              TEXT    NOT NULL,
            thread_pk       INTEGER NOT NULL REFERENCES threads(pk) ON DELETE CASCADE,
            internal_date   INTEGER NOT NULL,
            allmail_uid     INTEGER,
            size_estimate   INTEGER NOT NULL DEFAULT 0,
            snippet         TEXT    NOT NULL DEFAULT '',
            subject         TEXT    NOT NULL DEFAULT '',
            from_name       TEXT,
            from_email      TEXT,
            to_json         TEXT    NOT NULL DEFAULT '[]',
            cc_json         TEXT    NOT NULL DEFAULT '[]',
            bcc_json        TEXT    NOT NULL DEFAULT '[]',
            reply_to_json   TEXT    NOT NULL DEFAULT '[]',
            date_header     INTEGER,
            rfc_message_id  TEXT,
            in_reply_to     TEXT,
            references_json TEXT    NOT NULL DEFAULT '[]',
            list_id         TEXT,
            has_attachments INTEGER NOT NULL DEFAULT 0, -- from BODYSTRUCTURE at header time; the attachments table is exact once the body is read
            UNIQUE (account_id, id)
        );
        CREATE INDEX messages_by_thread ON messages (thread_pk, internal_date, pk);
        CREATE INDEX messages_by_date ON messages (account_id, internal_date DESC, pk DESC);
        CREATE UNIQUE INDEX messages_by_allmail_uid ON messages (account_id, allmail_uid) WHERE allmail_uid IS NOT NULL;
        CREATE INDEX messages_by_rfc_id ON messages (account_id, rfc_message_id) WHERE rfc_message_id IS NOT NULL;

        CREATE TABLE message_labels (
            message_pk    INTEGER NOT NULL REFERENCES messages(pk) ON DELETE CASCADE,
            label_id      TEXT    NOT NULL,
            account_id    TEXT    NOT NULL,
            internal_date INTEGER NOT NULL,
            PRIMARY KEY (message_pk, label_id)
        ) WITHOUT ROWID;
        CREATE INDEX message_labels_list ON message_labels (account_id, label_id, internal_date DESC, message_pk DESC);

        CREATE TABLE thread_labels (
            thread_pk     INTEGER NOT NULL REFERENCES threads(pk) ON DELETE CASCADE,
            label_id      TEXT    NOT NULL,
            account_id    TEXT    NOT NULL,
            last_date     INTEGER NOT NULL,
            message_count INTEGER NOT NULL,
            unread_count  INTEGER NOT NULL,
            PRIMARY KEY (thread_pk, label_id)
        ) WITHOUT ROWID;
        CREATE INDEX thread_labels_list ON thread_labels (account_id, label_id, last_date DESC, thread_pk DESC);
        CREATE INDEX thread_labels_label ON thread_labels (label_id, last_date DESC, thread_pk DESC);
        CREATE INDEX thread_labels_unread ON thread_labels (account_id, label_id, unread_count) WHERE unread_count > 0;
        """;

    private const string BlobsAndDrafts = """
        -- Blob cache on disk (LRU by size). The file is named after `id` (never reused: AUTOINCREMENT).
        -- `last_access` is a logical tick, not a clock.
        CREATE TABLE blobs (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            key         TEXT    NOT NULL UNIQUE,
            size        INTEGER NOT NULL,
            last_access INTEGER NOT NULL,
            created_at  INTEGER NOT NULL
        );
        CREATE INDEX blobs_lru ON blobs (last_access, id);

        -- Every deleted blob (eviction, removal or cascade) leaves its id here; the file is unlinked after commit.
        CREATE TABLE blob_trash (id INTEGER PRIMARY KEY);
        CREATE TRIGGER blobs_to_trash AFTER DELETE ON blobs
        BEGIN
            INSERT OR IGNORE INTO blob_trash (id) VALUES (old.id);
        END;

        CREATE TABLE bodies (
            message_pk INTEGER NOT NULL REFERENCES messages(pk) ON DELETE CASCADE,
            format     TEXT    NOT NULL CHECK (format IN ('full', 'raw')),
            blob_id    INTEGER NOT NULL REFERENCES blobs(id) ON DELETE CASCADE,
            size       INTEGER NOT NULL,
            fetched_at INTEGER NOT NULL,
            PRIMARY KEY (message_pk, format)
        );
        CREATE INDEX bodies_by_blob ON bodies (blob_id);
        CREATE TRIGGER bodies_drop_blob AFTER DELETE ON bodies
        BEGIN
            DELETE FROM blobs WHERE id = old.blob_id;
        END;

        CREATE TABLE attachments (
            pk            INTEGER PRIMARY KEY,
            message_pk    INTEGER NOT NULL REFERENCES messages(pk) ON DELETE CASCADE,
            part_id       TEXT    NOT NULL, -- MIME part path inside the message, as IMAP addresses it (for example "1.2")
            filename      TEXT    NOT NULL DEFAULT '',
            mime_type     TEXT    NOT NULL DEFAULT 'application/octet-stream',
            size          INTEGER NOT NULL DEFAULT 0,
            content_id    TEXT,
            inline        INTEGER NOT NULL DEFAULT 0,
            blob_id       INTEGER REFERENCES blobs(id) ON DELETE SET NULL,
            UNIQUE (message_pk, part_id)
        );
        CREATE INDEX attachments_by_blob ON attachments (blob_id);
        CREATE TRIGGER attachments_drop_blob AFTER DELETE ON attachments WHEN old.blob_id IS NOT NULL
        BEGIN
            DELETE FROM blobs WHERE id = old.blob_id;
        END;

        -- Drafts keep the body in the row (the blob cache is disposable, a draft is not).
        CREATE TABLE drafts (
            account_id TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            id         TEXT    NOT NULL,
            remote_id  TEXT,
            message_id TEXT,
            thread_id  TEXT,
            subject    TEXT    NOT NULL DEFAULT '',
            to_json    TEXT    NOT NULL DEFAULT '[]',
            cc_json    TEXT    NOT NULL DEFAULT '[]',
            bcc_json   TEXT    NOT NULL DEFAULT '[]',
            body_html  TEXT    NOT NULL DEFAULT '',
            sync_state TEXT    NOT NULL DEFAULT 'local_only' CHECK (sync_state IN ('local_only', 'synced', 'dirty')),
            discarded  INTEGER NOT NULL DEFAULT 0,
            updated_at INTEGER NOT NULL,
            PRIMARY KEY (account_id, id)
        ) WITHOUT ROWID;
        CREATE INDEX drafts_by_update ON drafts (account_id, updated_at DESC);

        CREATE TABLE sends (
            id                INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id        TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            draft_id          TEXT    NOT NULL,
            message_id_header TEXT    NOT NULL,
            token             TEXT    NOT NULL,
            mime              BLOB    NOT NULL,
            thread_id         TEXT,
            state             TEXT    NOT NULL CHECK (state IN ('pending', 'sending', 'sent', 'failed', 'cancelled')),
            attempts          INTEGER NOT NULL DEFAULT 0,
            uncertain         INTEGER NOT NULL DEFAULT 0,
            send_at           INTEGER NOT NULL,
            last_error        TEXT,
            sent_message_id   TEXT,
            sent_thread_id    TEXT,
            first_attempt_at  INTEGER,
            created_at        INTEGER NOT NULL,
            updated_at        INTEGER NOT NULL
        );
        CREATE INDEX sends_by_state ON sends (account_id, state, id);
        """;

    private const string JournalAndSearch = """
        CREATE TABLE operations (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id    TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            kind          TEXT    NOT NULL,
            changes_json  TEXT    NOT NULL,
            status        TEXT    NOT NULL CHECK (status IN ('pending', 'in_flight', 'applied', 'reverted', 'cancelled')),
            attempts      INTEGER NOT NULL DEFAULT 0,
            last_error    TEXT,
            inverse_of    INTEGER REFERENCES operations(id) ON DELETE SET NULL,
            undone        INTEGER NOT NULL DEFAULT 0,
            created_at    INTEGER NOT NULL,
            updated_at    INTEGER NOT NULL
        );
        CREATE INDEX operations_queue ON operations (account_id, status, id);

        -- Whole words, case and accent insensitive. Columns are the contract with GNSearch.
        CREATE VIRTUAL TABLE messages_fts USING fts5 (
            subject, sender, recipients, snippet, body,
            tokenize = 'unicode61 remove_diacritics 2'
        );
        -- Trigrams for CJK (no spaces between words). Only messages containing CJK characters go here.
        CREATE VIRTUAL TABLE messages_trigram USING fts5 (
            subject, sender, recipients, snippet, body,
            tokenize = 'trigram'
        );
        CREATE TRIGGER messages_drop_search AFTER DELETE ON messages
        BEGIN
            DELETE FROM messages_fts WHERE rowid = old.pk;
            DELETE FROM messages_trigram WHERE rowid = old.pk;
        END;
        """;

    private const string Contacts = """
        -- Addresses harvested from headers (people who wrote or were written to), with how often and when last.
        CREATE TABLE contacts (
            account_id TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            email      TEXT    NOT NULL COLLATE NOCASE,
            name       TEXT,
            last_seen  INTEGER NOT NULL,
            count      INTEGER NOT NULL DEFAULT 1,
            PRIMARY KEY (account_id, email)
        ) WITHOUT ROWID;
        CREATE INDEX contacts_by_rank ON contacts (account_id, count DESC, last_seen DESC);
        CREATE TABLE contact_blocklist (
            account_id TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            email      TEXT NOT NULL COLLATE NOCASE,
            PRIMARY KEY (account_id, email)
        ) WITHOUT ROWID;
        """;

    private const string Extras = """
        CREATE TABLE snoozes (
            account_id          TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            thread_id           TEXT    NOT NULL,
            until_at            INTEGER NOT NULL,
            created_at          INTEGER NOT NULL,
            restore_labels_json TEXT    NOT NULL,
            operation_id        INTEGER,
            remote_label_id     TEXT,
            PRIMARY KEY (account_id, thread_id)
        ) WITHOUT ROWID;
        CREATE INDEX snoozes_by_time ON snoozes (account_id, until_at);

        CREATE TABLE pins (
            account_id TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            thread_id  TEXT    NOT NULL,
            pinned_at  INTEGER NOT NULL,
            PRIMARY KEY (account_id, thread_id)
        ) WITHOUT ROWID;

        CREATE TABLE scheduled (
            account_id TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            draft_id   TEXT    NOT NULL,
            send_at    INTEGER NOT NULL,
            created_at INTEGER NOT NULL,
            send_id    INTEGER,
            late       INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (account_id, draft_id)
        ) WITHOUT ROWID;
        CREATE INDEX scheduled_by_time ON scheduled (account_id, send_at);

        CREATE TABLE templates (
            id        TEXT    NOT NULL PRIMARY KEY,
            name      TEXT    NOT NULL,
            subject   TEXT,
            body_html TEXT    NOT NULL DEFAULT '',
            to_json   TEXT    NOT NULL DEFAULT '[]',
            cc_json   TEXT    NOT NULL DEFAULT '[]',
            bcc_json  TEXT    NOT NULL DEFAULT '[]',
            position  INTEGER NOT NULL DEFAULT 0
        ) WITHOUT ROWID;
        CREATE INDEX templates_by_position ON templates (position, id);

        CREATE TABLE signatures (
            id        TEXT    NOT NULL PRIMARY KEY,
            name      TEXT    NOT NULL,
            body_html TEXT    NOT NULL DEFAULT '',
            position  INTEGER NOT NULL DEFAULT 0
        ) WITHOUT ROWID;
        CREATE INDEX signatures_by_position ON signatures (position, id);

        CREATE TABLE signature_assignments (
            account_id     TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            address        TEXT NOT NULL COLLATE NOCASE,
            new_message_id TEXT,
            reply_id       TEXT,
            PRIMARY KEY (account_id, address)
        ) WITHOUT ROWID;

        -- "Send mail as" addresses the user verified in Gmail (IMAP cannot list them), entered by hand.
        CREATE TABLE account_aliases (
            account_id TEXT    NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            address    TEXT    NOT NULL COLLATE NOCASE,
            name       TEXT,
            position   INTEGER NOT NULL,
            PRIMARY KEY (account_id, address)
        ) WITHOUT ROWID;
        """;
}
