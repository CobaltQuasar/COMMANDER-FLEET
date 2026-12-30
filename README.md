# COMMANDER FLEET

A Windows desktop utility suite built with .NET 10 / WPF. All apps share the
Commander visual identity (Dark Blue default theme, Consolas, square corners)
and tray/hotkey behaviors, while remaining separate executables.

Copyright (c) 2026 Cobalt. All rights reserved. Proprietary; see [LICENSE](LICENSE).

## Apps

| App | What it does | Default hotkey |
|---|---|---|
| **File Commander** | Dual-pane file manager | Alt+S |
| **Time Commander** | Alarms, events, calendar, clock | Alt+T |
| **Glyph Commander** | Tabbed text editor with syntax highlighting | Alt+G |
| **Dock Commander** | Tile launcher | Alt+Space |
| **Calc Commander** | Tray popup calculator with tape | Alt+C |
| **Clip Commander** | Clipboard history (text + images) | Alt+V |
| **Bitmap Commander** | Image viewer: zoom/pan, rotate, flip, slideshow, copy/save-as | Alt+P |
| **Node Commander** | Front end for Windows Remote Desktop (mstsc profiles/quick connect) | Alt+R |
| **Launch Commander** | Tray launcher listing all Commander apps (launch/show) | Alt+L |
| **Krypt Commander** | Local encrypted notes/password vault | Alt+X |

## Requirements

- Windows 10/11 (64-bit).
- Microsoft .NET Desktop Runtime 10.0 (x64), including WindowsDesktop.App.
  - Download: https://dotnet.microsoft.com/download/dotnet/10.0
  - winget: `winget install Microsoft.DotNet.DesktopRuntime.10`
- Framework-dependent single-file builds; the .NET runtime is not bundled.
- Glyph Commander additionally uses AvalonEdit (MIT); see
  `dist/GlyphCommander/THIRD-PARTY-NOTICES.txt`.

## Repository layout

```text
src/
  CommanderCore/      shared themes, dialogs, form helpers, startup manager
  FileCommander/
  TimeCommander/
  GlyphCommander/
  DockCommander/
  CalcCommander/
  ClipCommander/
  BitmapCommander/
  NodeCommander/
  LaunchCommander/
  KryptCommander/
dist/
  <App>/              published exe (ignored by git) + REQUIREMENTS.txt / notices
scripts/
  publish-all.ps1     publishes all apps into dist/<App>
```

## Build

```powershell
dotnet build COMMANDER-FLEET.sln -c Release
```

## Publish

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish-all.ps1
```

Or publish one app:

```powershell
dotnet publish src\CalcCommander\CalcCommander.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o dist\CalcCommander
```

## Shared core (CommanderCore)

`src/CommanderCore` contains the code shared by the apps:

- `ThemePalette` / `ThemeManager` - four suite themes (Dark, Dark Blue, BIOS Blue, Light),
  derived brushes, syntax colors, diff and category brushes, opacity steps.
- `ThemeSync` - shared theme selection in `%APPDATA%\Commander Fleet\theme.json`
  (Dark Blue default). Changing the theme in any app updates every other
  running Commander app live, and is remembered on next launch.
- `BiosUI`, `BiosWindow`, `BiosDialogs` — themed custom-chrome dialogs and frames.
- `FormHelpers` — themed input/button helpers.
- `StartupManager` — HKCU Run registration for the apps with a Start with
  Windows toggle (Dock Commander is overlaid from Launch/an existing session
  and has no toggle of its own).

Each app keeps its own namespace, icon, data folder, settings schema and
executable.

## Data locations

- File Commander: `%APPDATA%\FileCommander`
- Time Commander: `%APPDATA%\TimeCommander`
- Glyph Commander: `%APPDATA%\GlyphCommander`
- Dock Commander: `%LocalAppData%\DockCommander`
- Calc Commander: `%APPDATA%\CalcCommander`
- Clip Commander: `%APPDATA%\ClipCommander`
- Bitmap Commander: `%APPDATA%\BitmapCommander`
- Node Commander: `%APPDATA%\NodeCommander`
- Launch Commander: `%APPDATA%\LaunchCommander`
- Krypt Commander: `%APPDATA%\KryptCommander`
- Shared theme (all apps): `%APPDATA%\Commander Fleet\theme.json`

## Krypt Commander notice

Krypt Commander uses AES-256-GCM and PBKDF2-HMAC-SHA256 and stores its vault
locally. It is not independently audited; keep backups of your vault and
recovery key. The KEY tier uses a 4-digit code and is intentionally weak;
UNIQUE notes have no recovery.

## Colophon

*Scribed by the Ember Lizard and the Flash Dragon, sleepless wyrms keeping Cobalt's grimoire by starless lamplight. Errors are theirs; the fleet is his.*
