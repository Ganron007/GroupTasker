# GroupTasker

[![CI](https://github.com/Ganron007/GroupTasker/actions/workflows/ci.yml/badge.svg)](https://github.com/Ganron007/GroupTasker/actions/workflows/ci.yml)

**Pin groups of apps to your Windows taskbar — and open them all from one icon.**

GroupTasker lets you bundle shortcuts into groups (work tools, games, utilities…), pin each group to the taskbar as a single icon, and launch anything in it with one click. It runs quietly in your system tray, replacing a row of pinned icons with one tidy launcher.

<p align="center">
  <img src="img/Img.png" alt="GroupTasker configurator showing a pinned group of shortcuts" width="720">
  <br>
  <em>The GroupTasker configurator — organize your apps into groups and pin them to the taskbar.</em>
</p>

## Features

### Launching

- **One-click group flyouts** — click a pinned group icon to open a compact grid of its shortcuts. It stays open, so you can launch several apps in a row.
- **Global hotkey** — open your main group from anywhere with `Ctrl+Alt+G` (fully configurable in Settings).
- **System tray icon** — left-click opens your primary group, double-click opens the app, right-click jumps straight to any group.
- **Starts with Windows** — optionally launch hidden in the tray at sign-in, ready the moment you need it.
- **Instant reopening** — clicking a pin while GroupTasker is running in the tray opens the flyout immediately, no cold start.

### Adding shortcuts

- **Browse for anything** — apps, shortcuts, folders, documents, website shortcuts, and scripts (`.bat`, `.cmd`, `.ps1` and more) all work.
- **App picker** — find apps by name across everything installed: running apps, taskbar pins, Microsoft Store apps, and installed games.
- **Games included** — Steam, Epic, GOG, EA, Ubisoft, Rockstar, Battle.net, Riot and Amazon games are discovered automatically, including desktop shortcuts; duplicates merge into one entry.
- **Live apps that survive updates** — Store/MSIX apps (like Claude Desktop or Codex) keep working after they auto-update, with no re-pinning needed.
- **Paste a path or link** — type any file path, app link (`steam://…`, `ms-settings:…`), or Store app ID instead of browsing for it.

### Organizing

- **Drag to reorder** — rearrange shortcuts in the editor, or long-press and drag them right in the flyout. Saved instantly.
- **Custom icon & color per group** — use your own image for the taskbar pin and tint the flyout to match.
- **Search in the flyout** — optionally show a filter box per group; type to narrow the grid, `Esc` clears and closes.
- **Spot broken shortcuts** — missing apps are dimmed with a "Not found" hint, so dead entries are easy to clean up.
- **Remembers its place** — each group's flyout reopens where you left it.

### Accessibility & control

- **Fully keyboard-driven** — arrow keys move through the flyout, `Enter`/`Space` launches, `Esc` closes.
- **Right-click any shortcut** — open its folder, edit it, copy its path, view its Properties, or remove it from the group.
- **Screens readable** — buttons and shortcuts have proper labels for assistive technology.

### Reliability

- **Accurate icons** — GroupTasker follows each shortcut's real icon, and updates group icons automatically when an app changes its artwork (re-pin the group once to refresh the taskbar icon).
- **Backup & restore** — export all your groups to a single file and import them on any machine.
- **Crash-safe storage** — settings and groups are written atomically; crashes are logged to `%APPDATA%\GroupTasker\logs\` (kept for 7 days) to help diagnose problems.

## Get started

1. **Download** the latest release from [GitHub Releases](https://github.com/Ganron007/GroupTasker/releases) and extract the zip — nothing to install.
2. Run **`GroupTasker.App.exe`**.
3. Create a group and add your apps (**+ Add** to browse, or **⚡ Live** to pick from running/installed apps).
4. Click **Pin to taskbar** on the group, then drag the shortcut Explorer opens onto your taskbar.
5. Click the pinned icon (or press your hotkey) any time to open the group.

> Tip: configure your primary group, hotkey, and auto-start under **Settings** in the bottom bar.

## Requirements

- Windows 10 (version 1809 or later) or Windows 11, 64-bit
- Nothing else — the runtime is bundled in the download

## Build from source

```powershell
git clone https://github.com/Ganron007/GroupTasker.git
cd GroupTasker

dotnet build GroupTasker.sln
dotnet run --project src\GroupTasker.UI\GroupTasker.UI.csproj
```

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

## Project structure

```
src/
├── GroupTasker.Domain/         Core entities and interfaces
├── GroupTasker.Application/    Application services
├── GroupTasker.Infrastructure/ Windows integration (shell, icons, tray, storage)
└── GroupTasker.UI/             Desktop app (windows and view-models)
tests/
└── GroupTasker.UnitTests/      Automated tests (139)
```

## License

MIT — free to use, modify, and share. See [LICENSE](LICENSE).
