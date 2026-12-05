# Code guide

<img src="images/heygenda-logo-64.png" alt="" width="48" align="right">

This guide is a reference to the source tree: what each file does, where to make common changes, the command-line switches, and the tests. Read [ARCHITECTURE.md](ARCHITECTURE.md) first for the overall design. To find the code behind a user-visible behavior, start from [FEATURE-MAP.md](FEATURE-MAP.md).

## Getting started

```powershell
dotnet build HeyGenda.slnx
dotnet test HeyGenda.slnx
dotnet run --project src/HeyGenda.App -- --demo
```

- **SDK:** .NET 10. If it is installed only under `%LOCALAPPDATA%\dotnet` and is not on `PATH`, set `DOTNET_ROOT` to that folder before starting a built `HeyGenda.exe`.
- **Demo mode:** `--demo` uses labeled sample data in a temporary folder. Your real `%LOCALAPPDATA%\heygenda` is never touched.

## Repository layout

| Path | Contents |
| --- | --- |
| `HeyGenda.slnx` | Windows solution (five source projects and the tests). Run `dotnet` commands from the repository root. |
| `src/` | Source projects; see below. |
| `tests/HeyGenda.Tests/` | xUnit tests. |
| `installer/` | `publish.ps1` (build plus setup), `heygenda.iss` (Inno Setup script), `branding/` (setup artwork and its generator). |
| `design/` | `backgrounds/` (generator for the built-in background pictures), `compact-mail-reference.html` (the mail layout reference). |
| `docs/` | Documentation, `images/` (logo and banner), `screenshots/`. |
| `artifacts/` | Build output: `win-x64/` and `HeyGenda-setup.exe`. Ignored by git. |
| `contract/` | Task JSON Schema and golden fixtures, mirrored in heygenda-backend; see [contract/README.md](../contract/README.md). |
| `scripts/` | `reinstall-local.ps1`, `check-reader.ps1`, `snapshot-matrix.ps1` ([runbook](runbooks/windows-reinstall-check.md)). |

The cloud API, the OpenAPI contract, and the Docker Compose runtime are in [heygenda-backend](https://github.com/alondrauno/heygenda-backend).

## HeyGenda.Core

Plain .NET with no I/O. Everything here can be unit-tested directly.

| File | Contents |
| --- | --- |
| `Cloud/CloudApi.cs` | HTTPS client for the Hey Genda API: bearer auth, one token refresh at a time, `X-Request-ID`, typed `CloudApiException` codes. |
| `Cloud/CloudAccount.cs` | Email-code sign-in, spaces, entitlements, plans, devices, log out. |
| `Cloud/CloudContracts.cs` | `CloudKinds`, `SyncState`, `SyncStatus`, `SyncIssue` (with the note conflict copy), `ICloudSyncStore`. |
| `Cloud/CloudSyncEngine.cs` | Cloud Sync: enable and merge, outbox push in batches, pull, bootstrap, conflicts (`KeepBothAsync`), note pictures. |
| `Cloud/ArchiveClient.cs` | Mail Archive: ingest, search, delete. |
| `Cloud/Discovery/Ed25519.cs` | Ed25519 signature verification (RFC 8032, verify only; .NET has no Ed25519 API). |
| `Cloud/Discovery/DiscoveryManifest.cs` | Verification of the signed discovery manifest: the shared rules and error codes. |
| `Cloud/Discovery/DiscoveryClient.cs` | Primary, mirror, verified cache, bundled list; no redirects, conditional GET. |
| `Cloud/Discovery/EndpointFailoverHandler.cs` | `EndpointSelector` and the HTTP handler that fails over safely between endpoints. |
| `BuildEnvironment.cs` | dev or prod, fixed at compile time (`-p:HeyGendaEnvironment=dev`): data folder, endpoints, trusted keys, badge. |
| `Html/MailHtml.cs` | Builds the reader document: sanitized HTML, CSP, remote-image policy, plain-text rendering with links. |
| `Mail/ReaderPolicy.cs`, `Mail/MessageCount.cs`, `Mail/SpecialFolders.cs` | When remote images load; the message-count text; special-folder detection. |
| `Notes/NotesModels.cs` | `Note`, `NoteLink`, `NoteFolder`, `NoteSummary`, `NoteAsset`, `INoteStore`, `NoteChangeSet`. |
| `Notes/NotesBoard.cs` | The only writer of notes and folders: create, save content, organize, trash and purge, links, conflict copies, `ResolveConflictAsync`, `FindLinkedAsync`, remote apply. |
| `Notes/NoteAssets.cs` | Note pictures: sniffing, dimensions, per-picture and per-note limits, content-addressed files. |
| `Notes/NoteMerge.cs` | `NoteMerge` (line and block alignment, combine), `NoteConflictChoice`, and `MeetingNotes` (the meeting template). |
| `Config/Configuration.cs` | The configuration schema: `AppConfig`, `AppearanceSettings`, `BackgroundSettings` (with clamping and upgrades in `Normalized()`), `LayoutSettings`, `OAuthClientSettings`, `AccountConfig`, `IncomingSettings`, `OutgoingSettings`. Also `ProviderPresets` (Microsoft 365 and Gmail endpoints), `ConfigJson` (serializer options), `ConfigSchema` (version), and `ConfigWorkflow` (validation, import plans, plaintext and OAuth checks). |
| `Demo/SampleCatalog.cs` | Labeled sample mail, events, notes, and contacts for `--demo`. |
| `Html/HtmlMailSanitizer.cs` | `ToPlainText` (used for mail bodies) and `Sanitize` (strips scripts, event handlers, dangerous URLs, and remote images). |
| `Layout/LayoutArranger.cs` | Pure geometry for the dockable mail panes: a tree of `LayoutLeaf` and `LayoutSplit` nodes is turned into `LayoutFrames` and splitter hit areas. |
| `Mail/MailModels.cs` | `StoredMessage`, `StoredBody`, `StoredAttachment`, `QueuedOperation`, `OutgoingMail`, `RemoteFolder`, `RemoteSyncBatch`, `PersonalBatch`, `RemoteMailCommand`, results and failures, `MessageIdentity` (stable Message-ID), `MailText`. |
| `Organizer/OrganizerModels.cs` | `CalendarEntry`, `TaskEntry`, `ContactEntry`, `NoteEntry`, `CapabilityStatus`, `OrganizerFeature`. |
| `Ports/Ports.cs` | The interfaces implemented by the adapters, plus `SystemClock`, `SessionCache`, and `SyncReport`. |
| `Security/ConnectionPolicy.cs` | `SecretBundle`, `OAuthToken`, `TokenAudience`, and `ConnectionPolicy.Evaluate`, which decides whether an account may connect. |
| `Sync/MailPolicies.cs` | Small, tested decision tables: `ImapReconciler`, `Pop3Policy`, `SmtpStateMachine`, `SentCopyPolicy`, `ConflictPolicy`, `ModeTransition`, `TlsMapping`, `ProviderDiagnostics`. |
| `Sync/SyncCoordinator.cs` | Sync, send, retry, drafts, local commands, and the outbox for one account at a time. |
| `Tasks/TodoModels.cs` | Task entities (`TodoTask`, `Subtask`, `TaskList`, `ListGroup`, `RecurrenceRule`, `TaskReminder`, `TaskAttachment`, `CompletionRecord`, `TaskPreferences`) and `TodoChangeSet`. |
| `Tasks/TaskBoard.cs` | `ITaskStore` and `TaskBoard`, the only way to change tasks. Each change is a transaction with undo. |
| `Tasks/TaskQueries.cs` | Smart views, search (accent-insensitive), filters, and sorting. |
| `Tasks/Recurrence.cs` | Next-occurrence calculation on calendar dates. |
| `Tasks/Reminders.cs` | Wall-clock reminder times in the local zone, including the DST gap and overlap. |
| `Tasks/NaturalDateParser.cs` | Offline parser for quick add ("Call Sam tomorrow 3pm", "every month on the 1st"). |
| `Tasks/TodoTransfer.cs` | JSON export and import (`alondra1-todo` format, validated and with ids remapped), CSV, and iCalendar (`VTODO`). |

## HeyGenda.Mail

| File | Contents |
| --- | --- |
| `MailKitGateway.cs` | `IMailGateway` over MailKit. Covers IMAP and POP3 probing and fetch (checkpointed by UID or UIDL), bodies converted to text, attachment streaming with progress, flag and move commands, IDLE, and SMTP send with classified failures. |
| `MimeBody.cs`, `MimeHeaders.cs` | Picks the HTML and text bodies, embeds `cid:` pictures, lists attachments; header decoding. |

## HeyGenda.Persistence

| File | Contents |
| --- | --- |
| `SqlitePersonalStore.cs` | `personal.db`: messages, bodies, FTS5 index (`messages_fts`), attachments, checkpoints, queued operations, organizer cache. Schema versions use `PRAGMA user_version`. |
| `SqliteTaskStore.cs` | `todo.db`: one JSON column per entity plus indexed key columns. Includes an ordered `Migrations` list (schema 5), a pre-migration copy, refusal of newer files, online backup, and validated restore. Also the cloud outbox, versions, meta and sync issues (`ICloudSyncStore`). |
| `SqliteTaskStore.Notes.cs` | `INoteStore`: notes, folders, pictures and the FTS5 `notes_fts` index in `todo.db`. |
| `DpapiSecretStore.cs` | One DPAPI-protected file per account. |
| `ConfigFileStore.cs` | Atomic `config.json` writes with a `.bak` of the last good file. A file from a newer version is refused, never overwritten. |
| `AttachmentFiles.cs` | Mail attachment files under `files\`. |
| `TaskFileStore.cs` | Task attachments under `task-files\<task id>\`. Checks every path and removes orphaned files at startup. |

## HeyGenda.Providers

| File | Contents |
| --- | --- |
| `OAuthService.cs` | MSAL (Microsoft) and Google sign-in, separate token sets for mail protocols and for Graph or Google APIs, and refresh (`ITokenRefresher`). |
| `OrganizerGateway.cs` | `IOrganizerGateway` for Microsoft Graph and Google Calendar, Tasks, People, and Drive app data. |

## HeyGenda.App

| File | Contents |
| --- | --- |
| `App.xaml(.cs)` | Startup, crash log, command line, demo and theme switches. |
| `MainWindow.xaml(.cs)` | The shell: header, toolbars, mail list and reader, calendar, notes, contacts, the reminder overlay, keyboard shortcuts, snapshot mode. |
| `ViewModels/MainViewModel.cs` | `MainViewModel` (all non-To-do workspaces, responsive breakpoints, sync status), `WorkspaceChoice`, `AppServices` (composition root). |
| `Dialogs.cs` | Shared dialog frame and builders, plus Welcome, Settings (Appearance, Background, Mail, Accounts, Connections, Data, Cloud), Import, Account, Compose, palette editor, and `Alert`. |
| `Controls/MailBodyView.cs` | The isolated WebView2 reader: virtual host, blocked navigation, image loading, stale-navigation handling. |
| `Cloud/CloudController.cs` | Cloud state for the UI: status, periodic and soon-after-change sync, Mail Archive action. |
| `Cloud/CloudDialogs.cs` | Settings → Cloud (sign-in, plan, Cloud Sync, sync issues with Compare, archive, devices) and the archive search window. |
| `Notes/NotesView.xaml(.cs)` | The Notes workspace: sidebar, list, editor pane, conflict banner, menus, drag and drop, keyboard. |
| `Notes/NotesViewModel.cs` | Notes state and actions: views, search, open and autosave, pictures, links, mail notes, meeting notes, conflicts, import and export. |
| `Notes/NoteEditorHost.cs` | WebView2 host of the shared notes editor (`Assets/NotesEditor`): virtual hosts, picture serving, the message bridge. |
| `Notes/NoteConflictDialog.cs` | Compare versions of a conflicted note and resolve it. |
| `Notes/NotesSamples.cs` | Sample notes for demo mode, and the sample conflict for `--dialog=conflict`. |
| `ThemeService.cs` | Applies Light or Dark tokens and custom colors, and makes panels translucent when a background is on. |
| `Converters.cs` | Value converters used by the XAML. |
| `Controls/HeyGendaIcon.cs` | The icon element (`Kind`, `IconSize`). |
| `Controls/MailColumns.cs` | The one column layout shared by the mail column header and message rows (`ui:MailColumns.Apply`). |
| `Shell/MailDockPanel.cs` | The panel that hosts the folders, list, and reader, using `LayoutArranger`. |
| `Shell/BackgroundService.cs` | Loads, processes, imports, and deletes background pictures. |
| `Shell/BackgroundEditor.cs` | The Background section of Settings. |
| `Shell/ShellWindow.cs` | Themes native title bars with DWM. |
| `Shell/Snapshot.cs` | Renders windows and dialogs to PNG and measures control heights. |
| `Tasks/TodoViewModel.cs` | To-do state: sidebar, rows, details, calendar, summary, preferences, commands. |
| `Tasks/TodoView.xaml(.cs)` | To-do layout, drag and drop, keyboard. |
| `Tasks/TodoToolbar.xaml(.cs)` | Sort, filter, Important, undo, and More menu. |
| `Tasks/TodoItems.cs` | Row and cell view models (`TaskItemVm`, `SidebarItem`, `CalendarCellVm`, and others), and `TodoFormat`. |
| `Tasks/TodoDialogs.cs` | List, group, recurrence, and reminder dialogs. |
| `Tasks/TodoDataActions.cs` | Export, import, backup, restore, automatic daily backup. |
| `Tasks/TodoPrinter.cs` | Print-friendly checklist. |
| `Tasks/ReminderNotifier.cs` | 15-second reminder check, the reminder bar, and the Windows notification. |
| `Tasks/TodoSamples.cs` | Sample tasks for demo mode. |
| `Themes/Light.xaml`, `Dark.xaml` | Color tokens. Both files must define the same keys. |
| `Themes/Controls.xaml` | Size, radius, and font tokens and every control style. |
| `Themes/Icons.xaml` | Icon path data (24 × 24). |
| `Assets/` | `heygenda.ico`, `logo-64.png`, `Backgrounds/*.jpg`, `NotesEditor/` (the editor bundle, built in heygenda-backend `contract/notes-editor`; do not edit here). |

## Common changes

### Add a setting

1. Add the property with a default to the right class in `Config/Configuration.cs`. If old files need a different value, handle it in `Normalized()`.
2. Add the control in `Dialogs.ShowSettings` and copy its value back in the Save handler.
3. Add a test in `AcceptanceTests` or `UiDesignTests` for the default and for loading an older file.

### Add a color or brush

1. Add the key to **both** `Themes/Light.xaml` and `Themes/Dark.xaml`.
2. Use it with `{DynamicResource Key}` so theme changes apply live.
3. Run the tests. `UiDesignTests` fails if the palettes differ or text contrast is too low.

### Add an icon

1. Add a `Geometry` with the icon name to `Themes/Icons.xaml`. Draw it on a 24 × 24 grid as a stroke, not a fill.
2. Use it with `<ui:HeyGendaIcon Kind="Name" IconSize="16"/>` inside a button that has `AutomationProperties.Name` and a tooltip.

### Change the task schema

1. Add a field to the entity in `TodoModels.cs`. Fields are stored as JSON, so a new optional field needs no migration.
2. If a new indexed column or table is needed, **append** a step to `SqliteTaskStore.Migrations`. Never edit an existing step. Add a migration test next to `Migration_upgrades_old_files_and_keeps_a_backup`.
3. Make the change through a new `TaskBoard` method that builds a `TodoChangeSet` and its inverse.

### Add a smart view or sort

1. Extend the enum and the `SmartViews.Includes` or sort switch in `TaskQueries.cs`.
2. Add the sidebar entry in `TodoViewModel`.
3. Add a test in `TodoTests`.

### Add a dialog

Build it with `Dialogs.Create(title, owner, width, height)` and the shared helpers: `Field`, `Row`, `Check`, `Footer`, `Primary`, and `Cancel`. That gives it the themed frame, title bar, and footer. Use `Dialogs.Alert` instead of `MessageBox`.

### Change the mail protocol code

Put decisions in a policy in `Sync/MailPolicies.cs` (pure and testable). Keep `MailKitGateway` limited to the protocol calls, and keep `SyncCoordinator` limited to the order of steps.

### Rebuild generated artwork

- Background pictures: `design/backgrounds/generate.ps1`.
- Setup wizard images and the README banner: `powershell -ExecutionPolicy Bypass -File installer/branding/make-branding.ps1`.

## Command-line switches

| Switch | Effect |
| --- | --- |
| `--demo` | Labeled sample data in a temporary data folder. No provider is contacted. |
| `--home=<folder>` | Use another data folder instead of `%LOCALAPPDATA%\heygenda`. |
| `--perf` | Seed 10,000 local messages and write timings to `perf.txt`. |
| `--theme=light\|dark` | Force a theme (demo only). |
| `--sync` | Sync every account once at start-up, as F5 does (diagnostics; combine with `--snapshot`). |
| `--snapshot=<file.png>` | Render the window to a PNG after start-up. A `.txt` with measured heights is written next to it. |
| `--open=<workspace>` | Open `Mail`, `Calendar`, `To-do`, `Notes`, `Contacts`, or `Chat`. |
| `--width=<px>`, `--height=<px>` | Window size for a snapshot. |
| `--select=<task title>`, `--detail` | In To-do, select a task, or open the first task's details. |
| `--day=<n>` | In Calendar, select day *n* of the shown month (its events and Meeting notes). |
| `--dialog=<name>` | Open `compose`, `settings`, `background`, `mail`, `account`, `welcome`, `list`, `alert`, or `conflict` (a sample note conflict) and capture it. |
| `--exit` | Close after the snapshot. |

Example: `HeyGenda.exe --demo --open=To-do --theme=dark --snapshot=todo.png --exit`.

## Tests

`dotnet test HeyGenda.slnx` runs 141 tests. Six are opt-in and skipped by default:

- the 10 GB mailbox test runs when `HEYGENDA_SCALE_TEST_ROOT` names a scratch folder;
- `LiveMailTests` (5) run against two real mailboxes when `HEYGENDA_LIVE_MAIL_FILE` names a local, git-ignored file with `USER1`, `PASSWORD1`, `USER2`, `PASSWORD2`, `IMAP`, `POP3`, and `SMTP` (`host:port`) lines. They probe all three protocols, send from account 1 to account 2, sync over POP3 and IMAP in Online and Personal mode, save a draft, delete to Trash, and check that a port/security mismatch fails at once with its fix. Credentials are read at run time and never written.

| File | Covers |
| --- | --- |
| `AcceptanceTests.cs` | Config recovery and newer-file refusal; export without secrets; import rules; plaintext and OAuth blocking; provider presets; IMAP UIDVALIDITY; POP UIDL and deletion consent; SMTP uncertainty and outbox across restart; mode switch with pending sends; Online accounts not storing mail; HTML sanitizing; all 25 dock layouts; 10,000 messages indexed and searched. |
| `MailboxScaleTests.cs` | Search index rebuild, flags refresh keeping bodies searchable, optional 10 GB mailbox. |
| `TodoTests.cs` | Task engine, recurrence, DST reminders, natural-language dates, smart views, calendar, persistence and migration, backup and restore, import and export, attachments, 10,000 tasks, and a check that task code uses no network APIs. |
| `UiDesignTests.cs` | Two-row shell, header and toolbar heights, shared control styles, matching palettes, WCAG contrast, icon validity, background defaults and checks, themed dialogs, no network addresses in app markup. |

Tests use temporary folders (`Directory.CreateTempSubdirectory("heygenda-…")`) and a fixed clock where time matters. They never touch the real data folder or the network.
