# Hey Genda cloud on Windows (optional)

Hey Genda works fully without an account. Signing in to an Hey Genda account adds, on paid plans:

- **Cloud Sync:** tasks, lists, list groups, notes, note folders and note pictures, shared with the Android app and other PCs.
- **Mail Archive:** cloud copies of messages you choose, with search.

Everything is in **Settings → Cloud**. When Cloud Sync is on, a status button appears in the To-do toolbar. Every behavior with its code and tests: [FEATURE-MAP.md](FEATURE-MAP.md) (sections 8 and 9).

## How it works

| Part | Where |
| --- | --- |
| HTTP client: HTTPS only (plain HTTP only for loopback), bearer auth, one refresh at a time, `X-Request-ID` | `src/HeyGenda.Core/Cloud/CloudApi.cs` |
| Email-code sign-in, spaces, entitlements, plans, devices, log out | `CloudAccount.cs` |
| Sync engine: outbox push, then pull, conflicts, bootstrap merge | `CloudSyncEngine.cs` |
| Mail Archive client | `ArchiveClient.cs` |
| Outbox, versions, cursor and issues (todo.db schema 3; schema 5 adds the conflict copy of a note to its issue) | `src/HeyGenda.Persistence/SqliteTaskStore.cs` |
| Notes, folders and pictures: apply, upload before push, download after pull | `CloudSyncEngine.cs`, `src/HeyGenda.Core/Notes/NoteAssets.cs` |
| Note conflicts: compare and resolve | `src/HeyGenda.Core/Notes/NoteMerge.cs`, `NotesBoard.ResolveConflictAsync`, `src/HeyGenda.App/Notes/NoteConflictDialog.cs` |
| UI: status, background sync timer, archive action | `src/HeyGenda.App/Cloud/CloudController.cs` |
| UI: Settings → Cloud page, archive search window | `src/HeyGenda.App/Cloud/CloudDialogs.cs` |

- **Single writer.** `TaskBoard` stays the only writer of tasks and `NotesBoard` of notes. Remote changes go through their `ApplyRemoteAsync`, which writes the changes, their server versions and the cursor in one transaction, without queueing them again.
- **Outbox.** Once Cloud Sync has been set up, every local change is queued in `sync_outbox`, in the same transaction as the change. A queued item keeps its mutation id until a send is attempted, so retries are idempotent.
- **Order and patches.** A sync run pushes first, then pulls. Patches are JSON merge patches against the last server copy; a removed field is sent as `null`.
- **Pull safety.** A pull never overwrites an item that has unsent local edits.
- **Conflicts keep both versions.** The cloud version keeps the original id, and the local version becomes a new item named "… (conflict copy)". The conflict is listed under **Sync issues**. The copy is pushed in the same sync run.
- **Note conflicts can be resolved.** The issue remembers the note's conflict copy. A banner above the note, or **Compare** in Sync issues, opens both versions side by side; the user keeps one, combines both into the note, or keeps both. The copy goes to Trash and the result syncs under the original id.
- **Pictures.** Note pictures are uploaded before the note that uses them (by SHA-256, so each is uploaded once) and downloaded after a pull when a note needs them. Pushes are sent in batches of about 6 MB.
- **Turning sync on.** First, todo.db is copied to `backups\todo-before-cloud-*.db`. Then the cloud copy is downloaded and merged; nothing is replaced or deleted. A local default list that has never synced hands its tasks over to the cloud's default list, so each person has exactly one default list.
- **Plans.** The server's entitlements decide what is allowed. When a plan ends (`grace`, then `read_only`), nothing on the PC is deleted; new changes stay queued locally.
  - Access errors (`TENANT_NOT_FOUND`) turn Cloud Sync off and keep the data.
  - Network errors show the "Offline" state.
- **Secrets.** The refresh token is stored with DPAPI (`secrets\heygenda-cloud`), never in todo.db, config.json or logs. The access token is kept in memory only.
- **Task attachments.**
  - Files attached to a task are uploaded before the task (by SHA-256, once each).
  - Other devices' files download when opened, after a hash check, and are kept as `task-files\cloud\<sha>`.
  - Files attached before Cloud Sync handled attachments stay on this PC until the user agrees to upload them. This is asked once and can be changed on the Cloud page. Until then, their hash is not sent.
  - Opening a file never runs it. Only passive types whose bytes match their extension open, from a copy carrying the Mark of the Web; anything else is Save as only.
  - Upload failures show the reason with **Retry**. A busy server (`503`/`429`) keeps the file and the task queued.
  - On a conflict, attachments merge three-way; see the backend `contract/fixtures/todo-v1/merge-attachments.json`.
- **Not synced:**
  - Mail, contacts and per-device reminder delivery state.
  - Calendar events: the Windows Calendar shows the mail accounts' calendars, so the cloud events written by the Android app are not shown on Windows yet.
  - Data from the mail providers (account tasks, provider notes, contacts).
- **Payments.** Payment is a placeholder: the price list comes from the backend catalog, and upgrades will open from the account page. See heygenda-backend `docs/BILLING_SPEC.md`.

## Configuration

`config.json` → `cloud`: `baseUrl` (default: the API of this build's environment, which means "use signed discovery") and `syncMinutes` (default 5). For development, the environment variable `HEYGENDA_CLOUD_URL` overrides the address, for example `http://127.0.0.1:8080`. A fixed address must belong to the build's environment (or be loopback): a dev build never talks to prod and the reverse.

## Discovery and failover

With the default address the app learns its endpoints from the signed discovery manifest of its environment (heygenda-infra `discovery/README.md`; `Core/Cloud/Discovery`):

- **Verification:** Ed25519 over the exact bytes with a key the build trusts for its environment (`BuildEnvironment.TrustedKeys`), then environment, validity, monotonic version (no rollback) and the host allowlist. `DiscoveryTests` runs the 32 shared fixture cases in `contract/fixtures/discovery-v1`.
- **Sources:** primary (`config.<env>`), mirror (`config2.<env>`), the last verified manifest (`discovery-cache.json` in the data folder, verified again on every use), then the bundled list until `BuildEnvironment.BootstrapValidUntil`. No redirects; conditional GET. Nothing is fetched until the cloud is in use.
- **Failover** (`EndpointFailoverHandler`): another endpoint only after a transport error, a timeout or 502/503/504 (pausing that endpoint for `Retry-After`); 401/403/404/429 are never retried elsewhere; the same request body (and mutation ids) is sent again; a token refresh is never replayed on another endpoint after a transport failure.
- The trust lists are empty until the owner creates the signing keys; until then the bundled list is used.

## Dev and prod builds

`dotnet build -p:HeyGendaEnvironment=dev` (or `./installer/publish.ps1 -Environment dev`) builds **Hey Genda Dev**: data in `%LOCALAPPDATA%\heygenda-dev`, its own DPAPI entropy, dev endpoints and discovery keys, a DEV badge, and a setup with its own AppId that installs next to prod. `scripts/check-environment.ps1` fails a build that contains the other environment's endpoints (run by CI and the release workflow).

## Tests

- `tests/HeyGenda.Tests/CloudSyncTests.cs` runs against a scripted server and is always run. It covers the merge on enable, merge patches, conflicts, pull safety, restart, plan, access and offline errors, deletes, the HTTPS rule, and entitlements.
- `tests/HeyGenda.Tests/CloudLiveTests.cs` is opt-in and drives a PC data folder step by step against a running backend devserver:

```sh
# heygenda-backend:  go run ./cmd/devserver -addr 127.0.0.1:8080 -dir .dev -grant-paid
export HEYGENDA_CLOUD_URL=http://127.0.0.1:8080 HEYGENDA_DEVCODES=<backend>/.dev/codes.json HEYGENDA_E2E_HOME=<folder>
HEYGENDA_E2E_ACTIONS="signin:me@example.com;add:Pay rent;enable;sync;expect:Pay rent" dotnet test --filter CloudLiveTests
# then open the same data in the app:  HeyGenda.exe --home=<folder>
```

The steps are: `signin:<email>`, `add:<title>`, `rename:<old>=><new>`, `complete:<title>`, `delete:<title>`, `enable`, `sync`, `expect:<title>`, `expect-not:<title>`, `expect-issues:<n>`, `archive:<subject>` and `logout`.
