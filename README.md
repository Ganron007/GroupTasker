# GroupTasker

[![CI](https://github.com/Ganron007/GroupTasker/actions/workflows/ci.yml/badge.svg)](https://github.com/Ganron007/GroupTasker/actions/workflows/ci.yml)

A Windows taskbar group launcher — pin app groups to your taskbar and launch multiple shortcuts from a single icon flyout. Tray-resident, hotkey-driven, MIT-licensed.

<p align="center">
  <img src="img/Img.png" alt="GroupTasker configurator showing a pinned group of shortcuts" width="720">
  <br>
  <em>The GroupTasker configurator — group your favourite apps and pin them to the taskbar for one-click access.</em>
</p>

## Features

- **Group launchers** — create groups of shortcuts (apps, folders, URLs, store apps, and **live / auto-updating apps**) and pin them to the taskbar as a single icon
- **Live / auto-updating app support** — add Microsoft Store / MSIX apps (Claude Desktop, Codex, etc.) by their `AppUserModelId`. The AUMI is stable across updates, so the shortcut keeps working when the app version-folder changes (e.g. `WindowsApps\Claude_1.12603.1.0_…` → `Claude_1.12700.0.0_…`)
- **App picker** — search across running apps, pinned taskbar items, and every Microsoft Store app on the system (~300+ items from `shell:AppsFolder`)
- **Game library support** — the picker lists installed games from Steam, Epic, GOG, EA, Ubisoft, Rockstar, Battle.net, Riot, Amazon and other launchers (library folders + Start Menu + **desktop shortcuts**), even when the games aren't running; launchers themselves can be added too, and duplicate shortcuts merge into one entry
- **Game shortcuts** — add game `.url` protocol shortcuts (`steam://rungameid/…`, `com.epicgames.launcher://…`, `link2ea://…`) directly via **+ Add**; pinned launcher games launch the game, not the launcher
- **All shortcut kinds** — `.lnk`, `.url`, `.appref-ms` (ClickOnce), `.website` (pinned sites), scripts (`.bat`/`.cmd`/`.ps1`/`.vbs`/`.msc`), folders, documents, MSIX/Store apps, and URI-targeted shortcuts (`ms-settings:…`, `shell:…`); anything Windows can shell-execute works
- **Add by path/URL** — paste any path, protocol URI, or Store app ID directly into the configurator instead of browsing
- **Proper `.lnk` icon extraction** — reads `IconLocation` from `IShellLinkW` so separate `.ico` files (Ollama `app.ico`, Claude, Codex) get the right colourful icon
- **Global hotkey** — open your primary group from anywhere on the system. Default `Ctrl+Alt+G`, fully configurable in Settings (`Ctrl+Alt+G`, `Alt+F12`, `Ctrl+Shift+F1`, etc.)
- **Search / filter inside the flyout** — optional per-group type-to-filter box (enable "Show search box" in the group editor; off by default); matches shortcut name and target path. Esc clears, Esc again closes
- **Right-click context menu on flyout items** — Open file location, Edit shortcut, Copy path / AUMI, Properties (`SHObjectProperties` native Windows dialog), Remove from group
- **System tray icon** — GroupTasker lives in the tray. Left-click opens the primary group flyout, double-click opens the app window, right-click shows the group menu + Open configurator + Quit
- **Auto-start with Windows** — `HKCU\...\Run` + `--tray` flag, so the hotkey and tray work in the background the moment you sign in
- **Per-group custom icon + accent colour** — upload your own `.ico`/PNG for the taskbar pin; tint the flyout border with a hex colour
- **Export / import groups** — JSON backup of every group + shortcut, restorable on any machine
- **Lightweight flyout** — click the pinned icon to open a compact grid of shortcuts; stays open for multi-launch
- **Keyboard navigation** — arrow keys move focus through the grid, Enter/Space launches, Esc closes. Full flyout is keyboard-driven
- **Shortcut reorder** — drag-and-drop shortcuts in the editor, or long-press-and-drag directly in the flyout; changes persist immediately
- **Dead shortcut detection** — missing targets are dimmed with a "Not found" tooltip
- **Persistent position** — the flyout remembers its last position across launches
- **Single-instance** — clicking a pinned shortcut instantly opens the flyout via a background listener
- **Crash reporting** — unhandled exceptions are logged to `%APPDATA%\GroupTasker\logs\` (7-day rolling)

## Requirements

- Windows 10 1809+ (or Windows 11)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (to build)
- No runtime install needed to *run* a release build: the self-contained zip bundles the .NET 10 runtime (since v1.8.0 the only published variant).

## Quick start

```powershell
# Clone
git clone https://github.com/Ganron007/GroupTasker.git
cd GroupTasker

# Build
dotnet build src\GroupTasker.UI\GroupTasker.UI.csproj

# Run
dotnet run --project src\GroupTasker.UI\GroupTasker.UI.csproj

# Publish self-contained (bundles the .NET 10 runtime; ~48 MB zip after
# stripping PDBs; runs on any Windows 10/11 x64 with nothing to install)
dotnet publish src\GroupTasker.UI\GroupTasker.UI.csproj -c Release -r win-x64 --self-contained true -o out\GroupTasker
```

Run `GroupTasker.App.exe` from the published folder. (Pre-v1.8.0 releases also shipped a .NET Framework launcher shim + framework-dependent variant; both retired — the shim project remains in the repo but is no longer published.)

## Releases

Pre-built zips + release notes are attached to every GitHub Release at:
**https://github.com/Ganron007/GroupTasker/releases**

The latest is always at the top. Each release has:
- `GroupTasker-vX.Y.Z-win-x64.zip` — self-contained (≈48 MB, .NET 10 runtime bundled, nothing to install)
- `*.md5` — MD5 checksums

Release notes are attached to each GitHub Release.

## Usage

1. Launch GroupTasker — the configurator window opens, and a tray icon appears
2. Create a group, add shortcuts (click **+ Add** to browse for apps / `.lnk` shortcuts, or **⚡ Live** to pick a running or Microsoft Store app)
3. Open **Settings** (bottom bar) — pick a primary group, bind a global hotkey, optionally enable "Start with Windows"
4. Click **Pin to taskbar** on the group card — a `.lnk` shortcut is created in the `shortcut\` folder and Explorer opens so you can drag it to your taskbar
5. Click the pinned icon (or press the global hotkey) to open the flyout
6. In the flyout: type to filter, arrow-keys to navigate, Enter to launch, right-click for the context menu, Esc to close

## Project structure

```
src/
├── GroupTasker.Domain/        — Core entities, interfaces
├── GroupTasker.Application/   — Orchestration services
├── GroupTasker.Infrastructure/ — COM interop, icon extraction, persistence, Win32 P/Invoke
├── GroupTasker.UI/            — Avalonia desktop UI (views + view-models + Avalonia tray icon)
└── GroupTasker.Launcher/      — legacy .NET Framework 4.8 shim (no longer published since v1.8.0)
tests/
└── GroupTasker.UnitTests/     — xUnit unit tests (139 tests)
```

## Build notes

- Built with Avalonia 12.0.2 and .NET 10 (LTS)
- Uses Clean Architecture (Domain → Application → Infrastructure → UI)
- Single-variant distribution since v1.8.0: self-contained multi-file publish only (≈48 MB zip, PDBs stripped). No runtime install, no launcher shim in the zip. Trimming is intentionally off: built-in RCW COM marshaling breaks under `PublishTrimmed` (verified empirically — wrong data and a process crash in `IShellLinkW` calls); revisit after migrating typed COM to source-generated COM and replacing IDispatch `Shell.Application` automation. JSON persistence already uses source-generated contexts.
- The tray icon is Avalonia's built-in `TrayIcon` (UI project); WinForms was removed in v1.8.0, which also dropped the WindowsDesktop framework reference (~90 MB saved).
- CI: `.github/workflows/ci.yml` (build + test on every PR) and `release.yml` (build + zip + GitHub Release on every `v*` tag; verifies the tag matches `Directory.Build.props` before packaging).
- When publishing for a RID (`-r win-x64`), let `dotnet publish` build with that RID — do not combine it with `--no-build` after a non-RID solution build, or the app's own outputs will be missing. The release workflow checks every publish's exit code and verifies the app executable before zipping. Always publish into a *clean* output directory — overlaying different publish modes into one folder corrupts the runtime set.
- Version is managed in `Directory.Build.props`; bump it for each release.

## License

This project is licensed under the MIT License.
