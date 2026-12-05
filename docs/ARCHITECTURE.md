# Architecture

<img src="images/heygenda-logo-64.png" alt="" width="48" align="right">

Hey Genda is a Windows desktop app (WPF, .NET 10) for mail, calendar, tasks, notes, and contacts. It is **local-first**:

- Settings, the local mail copy, local tasks, and credentials live in one folder in the user's profile.
- Nothing is sent anywhere except to the mail and organizer accounts the user adds.
- Usage statistics are off by default; turned on (Settings → Data), the app sends counts only (registry values, never content, messages or stacks) to the Hey Genda cloud. Otherwise it contacts the cloud only after the user signs in (Settings → Cloud).

An **optional cloud** lives in a separate repository ([ADR 0001](https://github.com/alondrauno/heygenda-backend/blob/main/docs/decisions/0001-opt-in-cloud.md), [backend spec](https://github.com/alondrauno/heygenda-backend/blob/main/docs/BACKEND_SPEC.md)): a Go API with PostgreSQL in [heygenda-backend](https://github.com/alondrauno/heygenda-backend), sharing the task contract mirrored in [`contract/`](../contract) and the notes document format and editor. The Windows app uses it for sign-in, plans, Cloud Sync of tasks and notes, and the Mail Archive ([CLOUD.md](CLOUD.md)). See [Cloud backend](#cloud-backend).

[FEATURE-MAP.md](FEATURE-MAP.md) lists every feature with the code that implements it.

This page explains how the code is organized and how data moves through it. [CODE-GUIDE.md](CODE-GUIDE.md) is the file-by-file reference, and [GUIDELINES.md](GUIDELINES.md) has the rules for changing it.

## Repository layout

| Path | Contents |
| --- | --- |
| `HeyGenda.slnx`, `src/`, `tests/` | The Windows app and its tests. Everything below this section is about it. |
| `installer/` | Inno Setup script, publish script, and branded wizard artwork. |
| `design/` | Background generator and the mail layout reference. |
| `scripts/` | Local checks: reinstall check, reader check, snapshot matrix. |
| `contract/` | The task JSON Schema and golden fixtures written by the Windows serializer, mirrored in heygenda-backend ([contract/README.md](../contract/README.md)). |
| `docs/` | Documentation, images, screenshots, and the Windows runbook (`runbooks/`). |

The rest of Hey Genda lives in sibling repositories: [heygenda-backend](https://github.com/alondrauno/heygenda-backend) (Go API, OpenAPI contract, Compose runtime, decisions, backend runbooks), [heygenda-android](https://github.com/alondrauno/heygenda-android), [heygenda-ios](https://github.com/alondrauno/heygenda-ios), [heygenda-macos](https://github.com/alondrauno/heygenda-macos), and [heygenda-www](https://github.com/alondrauno/heygenda-www).

## Projects

```mermaid
flowchart TD
    App["HeyGenda.App<br/>WPF shell, view models, dialogs, themes"]
    Core["HeyGenda.Core<br/>models, rules, ports (no I/O)"]
    Mail["HeyGenda.Mail<br/>IMAP / POP3 / SMTP via MailKit"]
    Persistence["HeyGenda.Persistence<br/>SQLite, DPAPI, files"]
    Providers["HeyGenda.Providers<br/>OAuth, Microsoft Graph, Google APIs"]
    Tests["HeyGenda.Tests<br/>xUnit"]
    App --> Core
    App --> Mail
    App --> Persistence
    App --> Providers
    Mail --> Core
    Persistence --> Core
    Providers --> Core
    Tests --> Core
    Tests --> Mail
    Tests --> Persistence
    Tests --> Providers
```

| Project | Target | Depends on | Responsibility |
| --- | --- | --- | --- |
| `HeyGenda.Core` | `net10.0` | HtmlSanitizer (AngleSharp), for cleaning message HTML | Domain models, configuration schema, sync and security policies, the local task engine, and the **ports** (interfaces) that the other projects implement. No UI, file, database, or network code. |
| `HeyGenda.Mail` | `net10.0` | Core, MailKit | `MailKitGateway` implements `IMailGateway`: probing, folder listing, incremental fetch, bodies, attachments, flags and moves, IDLE, POP deletion, SMTP send. |
| `HeyGenda.Persistence` | `net10.0-windows` | Core, Microsoft.Data.Sqlite, ProtectedData | `SqlitePersonalStore` (local mail copy with FTS5 search, outbox, organizer cache), `SqliteTaskStore` (local tasks), `DpapiSecretStore`, `ConfigFileStore`, `AttachmentFiles`, `TaskFileStore`. |
| `HeyGenda.Providers` | `net10.0` | Core, MSAL, Google.Apis.Auth | `OAuthService` (sign-in and token refresh for Microsoft 365 and Google) and `OrganizerGateway` (calendar, tasks, contacts, notes over Microsoft Graph and Google APIs). |
| `HeyGenda.App` | `net10.0-windows10.0.19041.0` (WPF) | all of the above, CommunityToolkit.Mvvm, Microsoft.Web.WebView2 | Window shell, workspaces, view models, dialogs, themes, icons, backgrounds, reminders, and the composition root. Builds `HeyGenda.exe`. |
| `HeyGenda.Tests` | `net10.0-windows` | Core, Mail, Persistence, Providers | Acceptance, To-do, scale, and UI design tests. The UI tests read the XAML from the repository instead of referencing the App project. |

**The dependency rule:** only `HeyGenda.App` knows every project. Adapters depend on `HeyGenda.Core`, never on each other, and `HeyGenda.Core` depends on nothing. Mail, storage, and providers can each be replaced or faked in tests without touching the rest.

## Ports and adapters

Ports are declared in `HeyGenda.Core/Ports/Ports.cs`, except `ITaskStore`, which is in `HeyGenda.Core/Tasks/TaskBoard.cs`.

| Port | Adapter | Notes |
| --- | --- | --- |
| `IMailGateway` | `HeyGenda.Mail.MailKitGateway` | Stateless: every call gets the account and its secrets. |
| `IPersonalStore` | `HeyGenda.Persistence.SqlitePersonalStore` | `personal.db`. Writes arrive as one `PersonalBatch` per transaction. |
| `ISessionCache` | `HeyGenda.Core.Ports.SessionCache` | In-memory messages and bodies for Online accounts. |
| `ISecretStore` | `HeyGenda.Persistence.DpapiSecretStore` | One DPAPI-protected file per account under `secrets\`. |
| `ITokenRefresher` | `HeyGenda.Providers.OAuthService` | Refreshes Exchange and Graph tokens separately (`TokenAudience`). |
| `IOrganizerGateway` | `HeyGenda.Providers.OrganizerGateway` | Calendar, tasks, contacts, and notes in the user's Microsoft or Google account. |
| `ITaskStore` | `HeyGenda.Persistence.SqliteTaskStore` | `todo.db`. |
| `IClock` | `HeyGenda.Core.Ports.SystemClock` | Tests pass a fixed clock. |
| `IConflictSink` | `NullConflicts` (App) | Reports when both copies of a conflicting item were kept. |

## Composition and startup

1. `App.OnStartup` (`App.xaml.cs`) reads the command line and installs a crash handler that writes `logs\crash.txt`. It then calls `AppServices.CreateAsync(home)`.
2. `AppServices` (at the end of `ViewModels/MainViewModel.cs`) is the **composition root**. It creates the data folder, loads `config.json`, opens `personal.db` and `todo.db`, and wires every adapter into `SyncCoordinator` and `TaskBoard`.
   - If `todo.db` cannot be opened (for example, a file written by a newer version), only the To-do workspace is disabled. Mail and the other workspaces keep working.
3. `MainWindow` creates the `MainViewModel` and applies the theme and background. On first launch with no accounts it shows the welcome dialog: sample data, import, or add an account.
4. `--demo` (and `--perf`) point `home` at a temporary folder filled with labeled sample data, so a demo never touches real settings.

## Accounts and modes

Each `AccountConfig` has a kind (`Microsoft365`, `Gmail`, `Manual`), incoming settings (IMAP or POP3), outgoing SMTP settings, an authentication kind (password or OAuth), and a **mode**:

| Mode | Where messages live | Typical use |
| --- | --- | --- |
| **Online** | Only in memory (`SessionCache`) while the app runs. Nothing from the mailbox is written to disk. | Light use: the server remains the only copy. |
| **Personal** | In `personal.db`, with full-text search, attachments on disk, and a durable outbox. | Offline reading, POP3 accounts, large mailboxes. |

Switching modes goes through `ModeTransition.Evaluate`, which refuses to drop queued operations unless the user confirms. Leaving Personal mode deletes that account's local rows.

## Mail synchronization

`SyncCoordinator` (`HeyGenda.Core/Sync`) runs all mail work for one account at a time behind a per-account `SemaphoreSlim`:

1. Load the secrets and ask `ConnectionPolicy` whether connecting is allowed.
   - Plaintext needs explicit confirmation.
   - OAuth tokens are never sent to an unencrypted server.
   - A missing password or token stops the sync with a readable reason.
2. Refresh tokens through `ITokenRefresher`. Provider errors are translated by `ProviderDiagnostics`.
3. Fetch changes per folder with a stored checkpoint.
   - **IMAP:** `ImapReconciler` resets the local folder when `UIDVALIDITY` changes.
   - **POP3:** `Pop3Policy` deduplicates by UIDL. It deletes from the server only when the user enabled that, consented, and the local commit is durable.
4. Online accounts write into the `SessionCache`. Personal accounts commit one `PersonalBatch` per transaction.

**Sending** goes through `SmtpStateMachine`:
- A failure before the server accepted the message is retried automatically, with backoff.
- A connection lost after the message was handed over is **Uncertain**. It is kept in the outbox and never resent automatically, because that could send the same mail twice.
- `SentCopyPolicy` decides whether Hey Genda appends a copy to Sent or the provider already does.
- `MessageIdentity` gives every message a stable `Message-ID` (`…@heygenda.local`) so a retry can be recognized.

Local actions (read or unread, archive, delete, move) are applied locally first. For Personal accounts they are queued as `QueuedOperation`s and replayed against the server. `ConflictPolicy` resolves an item changed on both sides:
- a draft body changed in both places keeps both versions;
- flags changed in both places are merged;
- otherwise the side that changed wins.

## Organizer: calendar, contacts, account tasks

`OrganizerGateway` talks to Microsoft Graph and to the Google Calendar, Tasks, People, and Drive APIs:
- Features are turned on per installation (Settings → Connections → Features).
- `GetStatusAsync` reports a `CapabilityStatus`, for example "consent missing", instead of failing silently.
- Plain-text notes that earlier versions kept in the provider's **app folder** (OneDrive app folder or Drive app data) can be imported once into the local Notes module.
- For Personal accounts, organizer items are cached in `personal.db`.

The Calendar workspace shows account events, each with a **Meeting notes** action that opens or creates a linked local note. Local task dates appear in the To-do workspace's own calendar.

## Local Notes

Rich-text notes are local, stored in `todo.db`, and work without any account ([NOTES.md](NOTES.md)).

| Layer | Types |
| --- | --- |
| Domain (`HeyGenda.Core/Notes`) | `NotesBoard` (the single writer of notes and folders), `NotesModels`, `NoteAssets` (pictures by SHA-256), `NoteMerge` (conflict compare and combine, meeting template) |
| Persistence | `SqliteTaskStore.Notes.cs` (`notes`, `note_folders`, `note_assets`, FTS5 `notes_fts`) |
| Presentation (`HeyGenda.App/Notes`) | `NotesView`, `NotesViewModel`, `NoteEditorHost` (WebView2), `NoteConflictDialog` |
| Editor | The shared web editor (Tiptap/ProseMirror) built in heygenda-backend `contract/notes-editor` and copied into `Assets/NotesEditor`. Windows and Android run the same bundle, so documents round-trip exactly. |

## Local To-do

The To-do workspace works without any account or network access.

| Layer | Types |
| --- | --- |
| Domain (`HeyGenda.Core/Tasks`) | `TaskBoard` (the single entry point for changes), `TodoModels`, `Recurrence`, `Reminders`, `TaskQueries` (smart views, search, sort), `NaturalDateParser`, `TodoTransfer` (JSON, CSV, iCalendar) |
| Persistence | `SqliteTaskStore` (versioned migrations, online backup and restore), `TaskFileStore` (copied attachments) |
| Presentation (`HeyGenda.App/Tasks`) | `TodoViewModel`, `TodoView`, `TodoToolbar`, `TodoDialogs`, `TodoDataActions`, `TodoPrinter`, `ReminderNotifier` |

A change runs in this order:
1. `TaskBoard` builds a `TodoChangeSet` and its inverse.
2. It writes the change set in **one SQLite transaction**.
3. Only after that succeeds does it update memory and raise `Changed`.

If the write fails, memory stays as it was. The inverse goes onto a 50-step undo stack. [TODO.md](TODO.md) has the full design.

## User interface

| Part | Where | What it does |
| --- | --- | --- |
| Shell | `MainWindow.xaml(.cs)` | Two rows above the content: the header (logo, workspaces, search, Settings, window buttons) and a toolbar for the open workspace. The window is borderless (`WindowStyle="None"`) and draws its own caption and window buttons. |
| View model | `ViewModels/MainViewModel.cs` | Workspace selection, accounts, folders, message list, reading pane, calendar, notes, contacts, sync status, responsive breakpoints. |
| Mail layout | `Shell/MailDockPanel.cs`, `Core/Layout/LayoutArranger.cs` | Docks the folders, list, and reader on any edge, giving 25 combinations, with resizable splitters. `LayoutArranger` holds the geometry and is unit-tested. |
| Theme | `ThemeService.cs`, `Themes/Light.xaml`, `Themes/Dark.xaml`, `Themes/Controls.xaml` | Color tokens per theme, shape and size tokens, and the control styles. The user can override colors. |
| Title bars | `Shell/ShellWindow.cs` | Colors native dialog title bars (DWM) to match the theme. |
| Icons | `Themes/Icons.xaml`, `Controls/HeyGendaIcon.cs` | 62 stroke icons drawn from SVG path data. |
| Backgrounds | `Shell/BackgroundService.cs`, `Shell/BackgroundEditor.cs` | Built-in and custom pictures, processed locally (scale, blur, tone). |
| Dialogs | `Dialogs.cs`, `Tasks/TodoDialogs.cs` | Built in code on one shared frame: welcome, settings, account, compose, import, palette editor, alerts. |
| Snapshots | `Shell/Snapshot.cs` | `--snapshot` renders the window to a PNG for docs and visual checks. |

[UI-DESIGN.md](UI-DESIGN.md) covers the design system.

## Data folder

Everything Hey Genda stores is under `%LOCALAPPDATA%\heygenda`:

| Path | Contents |
| --- | --- |
| `config.json`, `config.json.bak` | Settings and accounts (no secrets). The previous good file is kept for recovery. |
| `secrets\` | Passwords and OAuth tokens, protected with Windows DPAPI for the current user. |
| `personal.db` | Local mail for Personal accounts, FTS5 search index, outbox, organizer cache. |
| `files\` | Downloaded mail attachments (pinned or cache). |
| `todo.db` | Local tasks, lists, groups, history, preferences; notes and note folders; Cloud Sync outbox, versions and issues. |
| `notes-assets\` | Note pictures, one file per SHA-256. |
| `task-files\` | Files attached to local tasks (copies). |
| `backups\` | Daily to-do backups (`*.atodo`, last 7 kept) and safety copies made before a restore. |
| `backgrounds\` | The user's own background picture, re-encoded. |
| `logs\crash.txt`, `perf.txt` | Last unhandled error and `--perf` timing output. |

The installer puts the program in `%LOCALAPPDATA%\Programs\Hey Genda`. It never touches the data folder, so updating or uninstalling keeps all data.

## Security model

- **Secrets:** stored only in `secrets\`, encrypted with DPAPI (`CurrentUser` scope plus an app-specific entropy). They are never written to `config.json` or included in an export.
- **OAuth:** public clients only. Hey Genda never stores a client secret. The user enters their own client ids ([OAUTH-SETUP.md](OAUTH-SETUP.md)).
- **Transport:** implicit TLS or required STARTTLS by default, verified with the operating system's certificate check. Unencrypted connections need explicit, repeated confirmation (`ConnectionPolicy`).
- **Mail content:** `HeyGenda.Mail.MimeBody` picks the HTML and text bodies from the MIME tree, embeds `cid:` pictures as `data:` URIs (so they show offline), and lists attachments. `Core/Html/MailHtml` cleans the HTML with an allow-list sanitizer (HtmlSanitizer on AngleSharp) and wraps it in a document with a strict Content Security Policy; `App/Controls/MailBodyView` shows it in an isolated WebView2 with scripts off. Remote images load only by the user's choice (`ReaderPolicy`), never through a proxy. Bodies and attachment bytes are never logged.
- **Files:** stored attachment paths are relative and checked to stay inside their folder before they are opened. Imported data is validated before anything is written.

## Threading and errors

- Libraries use `async` with `ConfigureAwait(false)`. The App resumes on the UI thread, so view-model state, `TaskBoard` changes, and `Changed` events all happen on the dispatcher.
- Sync for each account is serialized. Different accounts can sync in parallel.
- Expected failures (network, authentication, storage) become a status, such as "Offline" or "Sync failed", or a readable alert. An unhandled exception is written to `logs\crash.txt` and shown once before the app closes.

## Cloud backend

The backend is a stateless Go HTTP API with PostgreSQL, run with Docker Compose for now ([runbook](https://github.com/alondrauno/heygenda-backend/blob/main/docs/runbooks/compose.md)). It is a separate implementation; the Windows app stays C#/WPF and keeps working without it.

- **Implemented (Milestone B):** configuration from secret files only; PostgreSQL connection with retry and forward-only migrations (advisory lock, downgrade refusal); SMTP delivery; email one-time-code sign-in; 15-minute access tokens; rotating 30-day refresh tokens per device with reuse detection; logout and logout-all; audit log. 
- **Implemented (Milestone C):** Personal, Family, and Organization spaces; owner, admin, and member roles; emailed invitations bound to the invited address; member removal, leaving, and ownership transfer with a last-owner guarantee; device list and revocation; account deletion that releases the address ([retention](https://github.com/alondrauno/heygenda-backend/blob/main/docs/decisions/0003-retention.md)). Details: [API.md](https://github.com/alondrauno/heygenda-backend/blob/main/docs/API.md).
- **Implemented (Milestone D):** tasks, lists, groups, and completion history in the todo-v1 format, private per user within a space; versions with `If-Match` and conflict copies; reference checks and delete cascades; allowlisted portable settings; account export. Decisions: [ADR 0004](https://github.com/alondrauno/heygenda-backend/blob/main/docs/decisions/0004-cloud-task-storage.md).
- **Implemented (Milestone E):** change log written in the same transaction as every write (commit-ordered per space), paged bootstrap with a watermark, signed change cursors bound to user and space with `410` below the retention floor, idempotent push with per-device receipts, visible conflicts including delete-versus-edit, and a reference offline-first client used by the multi-device tests. Client rules: [ADR 0005](https://github.com/alondrauno/heygenda-backend/blob/main/docs/decisions/0005-sync-protocol.md).
- **Implemented (Milestone F):** retention job enforcing ADR 0003 (with cursor floors), Prometheus metrics on an internal port, alert rules, zero-downtime token-key rotation, readiness draining, a Caddy TLS proxy profile, encrypted backups (age, public key only on the server) with an automatic restore check of every dump, and a release pipeline that tests, scans, signs, and publishes images by digest behind a human approval. Runbooks: [production](https://github.com/alondrauno/heygenda-backend/blob/main/docs/runbooks/production.md), [backups](https://github.com/alondrauno/heygenda-backend/blob/main/docs/runbooks/backup-restore.md), [monitoring](https://github.com/alondrauno/heygenda-backend/blob/main/docs/runbooks/monitoring.md), [release](https://github.com/alondrauno/heygenda-backend/blob/main/docs/runbooks/release.md).
- **Implemented later (platform release 1.1):** notes, note folders and note pictures, calendar events, plans and entitlements, the Mail Archive, and the admin panel.
- **Windows client:** `HeyGenda.Core/Cloud` (`CloudApi`, `CloudAccount`, `CloudSyncEngine`, `ArchiveClient`) and `HeyGenda.App/Cloud`. The outbox lives in `todo.db`; remote changes are applied through `TaskBoard` and `NotesBoard`; see [CLOUD.md](CLOUD.md).
- **Boundary with local data:** [ADR 0002](https://github.com/alondrauno/heygenda-backend/blob/main/docs/decisions/0002-local-cloud-task-boundary.md). `TaskBoard` and `NotesBoard` stay the only writers; mail (except messages the user archives), calendar, contacts, provider notes, account tasks, and secrets are never uploaded.
- **Contract:** [openapi.yaml](https://github.com/alondrauno/heygenda-backend/blob/main/contract/openapi.yaml) and [todo-v1.schema.json](../contract/schemas/todo-v1.schema.json). Tests on both sides fail when code and contract disagree.

## Build and packaging

- From the repository root: `dotnet build HeyGenda.slnx` and `dotnet test HeyGenda.slnx`.
- `installer/publish.ps1` publishes a self-contained, single-file win-x64 build to `artifacts\win-x64`, then compiles `installer/heygenda.iss` with Inno Setup 6 into `artifacts\HeyGenda-setup.exe`.
- The setup is per-user and needs no administrator rights. Its branded wizard artwork comes from `installer/branding/make-branding.ps1`.
