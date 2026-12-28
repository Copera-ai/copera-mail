# Changelog

All notable changes to gnative. Each `## <version>` section is used as the
GitHub Release notes and the in-app (Sparkle) update notes.

## 0.6.10

- **Conversations open instantly (Mac and Windows)**: clicking a conversation shows what's already on your computer right away instead of first waiting for Gmail to send the older messages of the thread; those fill in by themselves a moment later, without blanking the reader.
- **New mail is ready before you click (Mac and Windows)**: when a message arrives, the app still reads its first 16 KB to spot login codes for the alert, and then downloads the whole message right away, so opening it from the list or the alert is instant. On Mac it is also prepared for display in advance.
- **Your clicks go first**: opening a conversation, an attachment or Show Original no longer waits behind background downloads on the Gmail connection.

## 0.6.9

- **Fixed (Mac)**: a new-mail or code alert in the notch could vanish the instant it appeared if you happened to click anywhere at that moment, so you heard the sound but never saw the message. Clicks elsewhere no longer close it; it stays for the time you chose, and Esc, the close button or its actions still dismiss it.

## 0.6.8

- **Much faster switching between conversations (Mac)**: going back to a conversation you already opened is near-instant, opening a new one no longer blanks the reader, and heavy HTML messages open several times faster, especially in dark mode. The next and previous conversations are prepared in advance when they're already on your Mac.
- **Show Original (Mac and Windows)**: like Gmail's — a summary with Message ID, when it was created and how long it took to arrive, From, To, Subject and the SPF, DKIM and DMARC results, plus Download Original (.eml) and Copy to clipboard above the full source. ⌥⌘U on Mac, Ctrl+Alt+U on Windows.
- **Mark as Read as a Banner Action (Mac and Windows)**: choose Archive, Move to Trash or Mark as Read for the first button of new-mail alerts (Settings › Notifications). The Windows notification now follows this setting too.
- **Account mailbox totals (Mac and Windows)**: each account's Settings page shows how many messages it has, Inbox unread, download progress, space used and when it last synced.
- **Fixed (Mac)**: "Account Settings…" in an account's right-click menu now opens that account's settings.

## 0.6.7

- **Cleaner notch alert (Mac)**: the new-mail alert in the notch now shows just the message; Archive (or your Banner Action), Reply and close appear when you hover it.

## 0.6.6

- **New mail in the notch (Mac), fixed and redesigned**: the notch alert was hidden under the menu bar and showed as a plain black shape. It now drops down from the notch with the sender, subject, a line of the message and the account, plus your Banner Action (Archive or Move to Trash), Reply and close buttons. Several new messages show "+N". Settings › Notifications previews exactly this alert.

## 0.6.5

- **Real mailbox counts (Windows)**: the sidebar shows the exact unread number from Gmail (for example 1,284) instead of "99+", the list header shows how many messages and unread a mailbox has, and the status line shows "Downloading mail… 4,200 of 22,000" while your mail is being fetched.

## 0.6.4

- **Real mailbox counts (Mac)**: the sidebar shows the exact unread number from Gmail (for example 1,284) instead of "99+", the list header shows how many messages and unread a mailbox has, and the status line shows "Downloading mail… 4,200 of 22,000" while your mail is being fetched.
- **Select mode (Mac and Windows)**: a Select button next to Refresh shows checkboxes on every conversation, with a bar to select all and Archive, Move to Trash, Mark read/unread them at once. No Shift or Cmd/Ctrl needed.
- **Choose how long alerts stay (Mac)**: Settings › Notifications › Keep in the notch for, and Settings › General › Keep on screen for sign-in codes, from 5 to 30 seconds or until dismissed.
- **Fixed (Mac)**: the new-mail Preview button now shows what you chose: a notch alert, a Notification Center banner, or both.
- **Smoother list (Windows)**: reading a conversation no longer rebuilds the sidebar and account rail, and bursts of sync updates are combined, to stop the list flashing when you open unread mail.

## 0.6.3

- **Update window (Windows)**: when a new version is ready, Copera Mail shows what's new with Restart and Update / Later, and the Restart to update button now stands out in the accent color.
- **Sharper, full-size icon (Windows)**: the app icon no longer looks tiny in the taskbar, Start menu and tray.
- **Fixed (Windows)**: a refreshed conversation row is updated in place, so the selection and the open conversation are kept.

## 0.6.2

- **Easier sign-in**: the inbox step now explains in two numbered steps that Copera Mail needs an app password, not your Google password, with a button to create one and a hint when what you typed isn't a 16-letter app password.
- **Pasting the app password just works**: spaces, line breaks and invisible characters that come along when copying from Google are removed.
- **New mail in the notch (Mac)**: choose where new mail shows up — Notch only, Notch and Notification Center, Notification Center only, or None — for all inboxes and per inbox (Settings › Notifications).
- **Move to Trash and multi-select (Windows)**: hover a conversation for Archive, Move to Trash and Mark read/unread; Ctrl/Shift-click or Ctrl+A to select several and act on all of them; Archive and Move to Trash buttons at the top of the open conversation.
- **Fixed (Windows)**: opening an unread conversation no longer gets stuck on "Loading conversation…".
- **Fixed (Windows)**: "Draft with AI" in a reply no longer draws the composer over the conversation header.

## 0.6.1

- **New notification sound**: new-mail notifications now play Copera Mail's own sound instead of the system default.

## 0.6.0

- **gnative is now Copera Mail**: new name, new icon, same app. It installs as a separate app ("Copera Mail") with its own data, so add your inboxes again with an App Password. gnative is no longer maintained.
- **Fixed**: a rare crash when an AI feature that uses the local `claude` or `codex` CLI finished.

## 0.5.0

- **Sign in with a Google App Password**: gnative now connects to Gmail the way classic mail apps do, over IMAP and SMTP with an App Password. No more Google sign-in window, no OAuth limits. Add an inbox with your email, then paste the App Password; a step-by-step guide shows how to create one. Accounts added with Google sign-in in older versions must be added again: this version starts with a fresh mail database.
- **Login codes in the notch**: a sign-in code that arrives while you are in another app shows up in the MacBook notch (a floating pill on Macs without one). The banner and the notification stay available in Settings › General › Sign-in Codes.
- **New mail in seconds without a server**: new messages arrive through IMAP IDLE straight from Gmail.
- **Labels**: create, rename (nested labels move with it) and delete labels from gnative.
- **Paperclip right away**: the attachment icon shows in the list before you open the message.
- **Send mail as**: add the addresses you verified in Gmail under Send mail as in Settings › Account › Aliases and pick them in the composer.
- **Removed**: Gmail filters editing (not available over IMAP).

## 0.4.0

- **Views**: group two or more accounts into a view of their own. Click "+" in the account bar and choose Add View…, pick a name and the accounts, and the view gets its own circle under "All accounts". It works like the unified inbox, but only for those accounts: the mailboxes, counters, labels and search show only their mail, and the circle's badge is their unread total. Right-click a view to edit, mark all as read or delete it; drag to reorder.
- **Account order is kept**: the order you set by dragging accounts in the bar now survives a restart.

## 0.3.9

- **Quitting no longer affects your other devices**: closing gnative used to turn off Gmail push for the whole mailbox, so gnative on another device could stop getting new mail right away. It now leaves push on.
- **Removing an account stays on this Mac**: it deletes the local mail and sign-in only. If you also want to revoke gnative's access to the Google account, tick the new option in the confirmation. That may sign out gnative on your other devices.

## 0.3.8

- **Sign-in code banner**: opening a verification email shows the code at the top of the conversation in large digits with a Copy Code button (⇧⌘C). When a thread holds several code emails, it shows the latest one. Copying marks the thread read and respects the clear-clipboard setting. Magic-link emails get an "Open Sign-in Link" button.
- **Fewer false codes**: CI notifications (like a GitHub Actions run with a commit hash) no longer trigger the code pop-up. Codes now need a real verification phrase, and commit hashes, order numbers and promo codes are ignored.

## 0.3.7

- **No more endless "Syncing…"**: when Gmail's rate limit is hit, the whole account pauses for the time Gmail asks, what you are doing goes first when it resumes, and background downloads wait a few minutes. The footer says "Gmail limit reached — retrying in Ns" or "Waiting for Gmail…" instead of a bare "Syncing…". Every sync step now has a deadline and fails visibly instead of hanging.
- **Preview the code pop-up**: a Preview button in Settings › General › Sign-in Codes shows the pop-up with an example code, and it moves live as you change the position or distance.
- **Diagnostics**: privacy-safe logs (no subjects, addresses or content) to find sync problems.

## 0.3.6

- **Dark mode catches every hard-to-read email**: after a message renders, gnative checks the colours the text actually ended up with and lightens anything too dark for its background, including colours set with transparency, CSS classes or variables. Message scripts stay off, and the check runs isolated from the email.

## 0.3.5

- **True dark mode for emails**: light emails are adapted to dark the way Gmail's mobile app does it (dark backgrounds, light text, brand colors kept, images untouched). Emails that are already dark show as designed. "Always light" is still available in Settings › Reading & Privacy.
- **Tables keep their layout**: columns no longer collapse letter by letter, and icons keep their size.
- **Image-only emails show again**: the tracker blocker now removes only tracking pixels, not every image from mailing platforms.
- **Code pop-up placement**: the sign-in code pop-up now appears at the bottom center, above the Dock. Choose the position and the distance from the edge in Settings › General › Sign-in Codes.

## 0.3.4

- **Readable emails in Dark Mode**: text that would be too dark on its background is lightened automatically, designed emails show on a light card at full brightness (no more washed-out look), and you can choose Automatic, Always light or Match app theme in Settings › Reading & Privacy, or flip a single message from its ⋯ menu.
- **Copying a one-time code marks the email read**, from the notification, the reader, the menu bar or the code HUD.

## 0.3.3

- **Write with AI, inline**: "Draft with AI" opens a prompt bar in the composer with live progress, a Stop button and streaming text. Afterwards, refine it with "Describe your change", Polish, Shorter, Longer, More formal, More casual or Fix grammar, with undo and redo.
- **Set up AI works**: without a provider, Draft with AI explains what's needed and opens Settings › AI.
- **Discard drafts**: a trash button in the composer (⇧⌘D) deletes the draft, with Undo.
- **Cleaner reply drafts**: a draft shows in the conversation as a compact "Draft" row, and empty drafts are no longer saved.
- **Opening from a notification marks it read**, following your Mark as Read setting.
- **Check for Updates in Settings › Advanced**, with the last check time.
- **Codex speed and effort**: choose Fast mode and reasoning effort for Codex, and effort for Claude.

## 0.3.2

- **Sync no longer loops**: an idle account waits between checks again, so CPU stays low and the footer returns to "Synced".
- **Every mailbox loads**: Starred, Sent, Drafts, Spam, Trash, All Mail and labels fetch their first page when opened and keep loading as you scroll.
- **Background download**: unopened mail (unread first) downloads in the background using spare quota, so it shows attachments, appears in local search and works offline. Turn it off in Settings › Advanced.
- **Instant new mail**: Gmail push is on again and new messages are downloaded in full before the notification appears; the app also resyncs after wake and network changes.

## 0.3.1

- **Scrolling loads more mail**: reaching the end of the list loads the next page right away, based on the scroll position.
- **Faster pages, no more stuck "Syncing…"**: the list downloads only headers and snippets (bodies load when you open a conversation), Gmail quota costs match Google's current limits, and background sync never waits behind a page load. Requests now time out instead of hanging.
- **Lower CPU**: the syncing ring on the account rail no longer redraws the whole window every frame.
- **Snippets**: text like "We&#39;re" now shows as "We're".

## 0.3.0

- **Smoother list**: the message list no longer reloads every row on each update; scrolling while mail syncs stays responsive and idle CPU use drops sharply.
- **Sync status**: the footer no longer gets stuck on "Syncing 100 of 100"; it returns to "Synced" after each load, error or cancel.
- **Each account keeps its place**: every account (and All accounts) remembers its mailbox, label, open conversation, filter, sort and search, also across launches.
- **Add Account can be cancelled**: closing the Google tab no longer leaves the button stuck; Cancel, Open the page again and a 5-minute timeout.
- **Remote images**: images load normally; they stay blocked in Spam (and everywhere if you turn on Prevent remote images). Known trackers are still blocked.

## 0.2.0

- **Swift rewrite**: gnative is now a 100% native Swift app (SwiftUI + AppKit), replacing the Rust build.
- **Accounts with color**: each Gmail account has its own color and avatar ring, and an account bar switches between them without mixing selection or notifications.
- **Conversation view**: threads render as a conversation with per-message rows, quoted-text folding and remote-content blocking.
- **Composer**: new message, reply and forward with signatures, drafts and mailto: links.
- **AI**: bring-your-own-key assistance for summaries and replies, kept per account.
- **Per-account Settings**: sync, signature, notifications and AI are configured for each account separately.
- **Menu bar and HUD**: unread count in the menu bar and a quick HUD, plus a Focus Filter to pick which accounts notify you.
- **Updates**: automatic Sparkle checks every hour, with EdDSA-signed releases.

## 0.1.0

- **First Swift build**: native Swift project skeleton with an empty main window and automatic update checks (Sparkle).
