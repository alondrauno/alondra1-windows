<p align="center">
  <img src="docs/images/heygenda-banner.png" alt="Hey Genda: local-first mail, calendar, and to-do for Windows" width="880">
</p>

[![ci](https://github.com/alondrauno/heygenda-windows/actions/workflows/ci.yml/badge.svg)](https://github.com/alondrauno/heygenda-windows/actions/workflows/ci.yml)

**Hey Genda** is a calm, lightweight Windows app for your mail, calendar, tasks, notes, and contacts.

- **Local-first.** Your settings, local mail, tasks and notes live on your PC, and To-do and Notes work with no account or network at all.
- **Private.** No ads, and usage statistics only if you turn them on (counts, never content). It connects only to the mail accounts you add and, if you choose, to the optional Hey Genda cloud.

<p align="center">
  <img src="docs/screenshots/mail-light.png" alt="Hey Genda mail in the light theme" width="49%">
  <img src="docs/screenshots/todo-dark.png" alt="Hey Genda to-do in the dark theme" width="49%">
</p>

## Highlights

- **Mail:**
  - Microsoft 365, Gmail, and any IMAP, POP3, or SMTP provider.
  - Each account can be *Online* (server only) or *Personal* (full offline copy with search).
  - Safe sending that never duplicates a message.
  - Dockable layout.
- **To-do:** lists and groups, steps, due dates, repeats, reminders, natural-language quick add, smart views, a task calendar, undo, and backup, import, and export. All of it works offline.
- **Notes:** rich text with tables, checklists and pictures, folders, search, links to tasks, events and mail, and export. Stored locally; the same editor as the Android app.
- **Calendar and Contacts:** from your connected Microsoft 365 or Google accounts, with meeting notes for any event.
- **Optional cloud (paid plans):** Cloud Sync of tasks and notes with Android and other PCs, and a Mail Archive with search.
- **Your look:** light and dark themes in the Hey Genda lavender palette, custom colors, and background pictures that are processed on your PC.
- **Simple install:** a per-user setup with no administrator prompt. Updates and uninstalls never touch your data.

See [docs/FEATURES.md](docs/FEATURES.md) for the complete list, and [docs/FEATURE-MAP.md](docs/FEATURE-MAP.md) for every atomic feature with its code and tests.

## Install

Download `HeyGenda-setup.exe` from [Releases](https://github.com/alondrauno/heygenda-windows/releases), or build it yourself as shown below. It installs to `%LOCALAPPDATA%\Programs\Hey Genda` and adds a Start menu shortcut and an entry in Settings → Apps.

Your data lives in `%LOCALAPPDATA%\heygenda`. Installing a newer version or uninstalling keeps it.

On first launch, choose sample data, import a configuration, or add an account. For Microsoft 365 or Gmail sign-in, register a free public OAuth client first ([docs/OAUTH-SETUP.md](docs/OAUTH-SETUP.md)).

## Build from source

You need the .NET 10 SDK on Windows. For the setup program you also need Inno Setup 6.

```powershell
dotnet build HeyGenda.slnx                          # build
dotnet test HeyGenda.slnx                           # run the tests
dotnet run --project src/HeyGenda.App -- --demo     # try it with sample data
./installer/publish.ps1                             # self-contained build + artifacts/HeyGenda-setup.exe
./installer/publish.ps1 -Environment dev            # Hey Genda Dev: own data folder, dev endpoints, DEV badge
```

Optional test settings (scale test, live mailboxes, fixture updates) are listed in [.env.example](.env.example).

`--demo` uses labeled sample data in a temporary folder and never contacts a provider.

## Documentation

| Document | For |
| --- | --- |
| [Features](docs/FEATURES.md) | Everything Hey Genda does today, by workspace, and the known gaps. |
| [Feature map](docs/FEATURE-MAP.md) | Every capability, feature and atomic feature with status, code, tests, and recipes for adding features. |
| [Notes](docs/NOTES.md) | The rich-text Notes module: editor, storage, pictures, sync, limits. |
| [Cloud](docs/CLOUD.md) | Optional Hey Genda account: Cloud Sync of tasks and notes, and Mail Archive (paid plans), and how to test against the backend. |
| [Architecture](docs/ARCHITECTURE.md) | Projects, ports and adapters, sync, storage, security, threading. |
| [Code guide](docs/CODE-GUIDE.md) | File-by-file reference, common changes, command-line switches, tests. |
| [Guidelines](docs/GUIDELINES.md) | Principles and rules for code, data, security, UI, testing, and releases. |
| [UI design](docs/UI-DESIGN.md) | Design tokens, palette, icons, responsive behavior, backgrounds. |
| [To-do](docs/TODO.md) | The local task engine in depth: entities, storage, behavior, formats, shortcuts. |
| [OAuth setup](docs/OAUTH-SETUP.md) | Registering Microsoft and Google clients. |
| [Delivery notes](docs/DELIVERY-NOTES.md) | Release history and what was verified. |
| [Reinstall check](docs/runbooks/windows-reinstall-check.md) | The milestone check: uninstall, fresh install, import, sync, snapshot. |
| [Task contract](contract/README.md) | The task JSON Schema and golden fixtures shared with the cloud. |

## Repository layout

| Path | Contents |
| --- | --- |
| `HeyGenda.slnx`, `src/`, `tests/` | The app (five projects) and its xUnit tests. |
| `installer/` | Inno Setup script, `publish.ps1`, setup wizard artwork. |
| `design/` | Background picture generator and the mail layout reference. |
| `scripts/` | Reinstall check, reader check, snapshot matrix. |
| `contract/` | Task JSON Schema and fixtures, mirrored in the backend. |
| `docs/` | Documentation, images, and screenshots. |

## CI/CD

| Workflow | When | What |
| --- | --- | --- |
| [`ci`](.github/workflows/ci.yml) | push to `main`, pull requests | Restore, build, and test on `windows-latest` (.NET 10); UI quality gate (below); both builds published and checked for the other environment's endpoints; Markdown link check; gitleaks. |
| [`release`](.github/workflows/release.yml) | push to `main`, tag `vX.Y.Z` | Every main push: the dev setup (Hey Genda Dev) as a workflow artifact. A tag: runs `ci`, checks the tag against `MyAppVersion`, builds the prod setup, then waits for approval in the `prod` environment; only then is it signed, verified and published with its SHA-256 checksum. |

### UI quality gate

Every UI change passes the same checks locally and in CI (AL1-SPEC-0014 §10; design system and policy in
heygenda-strategy `design-system/` and `quality/`). `git config core.hooksPath .githooks` once makes commits and pushes
require a passing report for exactly the staged tree; `python -I tools/quality_gate.py` writes it (`.ui-quality/`).

- `python -I tools/design_lint.py`: every brush in `Themes/Light.xaml` and `Themes/Dark.xaml` is the pinned
  design-system token (`design/`, mapped in `design/token-map.json`), no other color literals unless listed with a
  reason, tag palette and contrast in both themes.
- `python -I tools/ui_gate.py`: the app's own `--snapshot` of My Day, Planned, a list, a task with steps, Notes,
  Calendar and Settings, in both themes at 1024×640 (100 %), 1366×768 (125 %) and 1920×1080 (150 %), with the shared
  synthetic dataset (`tests/ui-dataset.json`, imported with `--import-todo`) and a fixed clock (`--clock=`). Each
  snapshot's geometry report (`Shell/GeometryCheck`) and accessibility report (`Shell/AccessibilityCheck`: spoken
  names, 24×24 targets, nothing cut at the side) must be clean; with `A1_VISUAL=1` (CI) the 100 % pictures are compared
  with the reviewed baselines in `tests/ui-baselines/`. New baselines come from a `ci` run started with
  `visual_candidates` and are committed only after a person has looked at every image.

Repository settings: environment `prod` with required reviewers and the secrets `WINDOWS_SIGNING_PFX_BASE64`, `WINDOWS_SIGNING_PASSWORD`. All third-party actions are pinned to commit SHAs.

## Related repositories

The optional cloud (Go API, OpenAPI contract, the shared notes editor, decisions, runbooks) is in [heygenda-backend](https://github.com/alondrauno/heygenda-backend); the Windows app uses it only after the user signs in. Other clients: [heygenda-android](https://github.com/alondrauno/heygenda-android), [heygenda-ios](https://github.com/alondrauno/heygenda-ios), [heygenda-macos](https://github.com/alondrauno/heygenda-macos) (not started). Website: [heygenda-www](https://github.com/alondrauno/heygenda-www).

## Logo

<img src="docs/images/heygenda-logo-512.png" alt="Hey Genda logo" width="128">

The Hey Genda bird is in [`docs/images`](docs/images):
- transparent PNGs at 64, 512, and 1024 px;
- the README banner.

The app icon is `src/HeyGenda.App/Assets/heygenda.ico`. The banner and the setup wizard artwork are generated by `installer/branding/make-branding.ps1`.

## License

[MIT](LICENSE)
