# ZZZ Browser

[简体中文](README.md) | [English](README.en.md) | [日本語](README.ja.md) | [Français](README.fr.md) | [Deutsch](README.de.md) | [한국어](README.ko.md) | [繁體中文](README.zh-TW.md)

Official website: [zzz.campusphere.ltd](https://zzz.campusphere.ltd/)

ZZZ is a lightweight, open-source browser for Windows, built with .NET Framework 4.8, WPF, and Microsoft WebView2. It uses the system WebView2 Runtime instead of bundling Chromium and can keep all browser data beside the executable for portable use.

Current version: **2.3.3**

## Download

Download the latest build from [GitHub Releases](https://github.com/zengjiangy/ZZZ/releases/latest):

| File | Platform |
|---|---|
| `ZZZ-v2.3.3-win-x64.exe` | Native Windows x64 build |
| `ZZZ-v2.3.3-win-x86.exe` | 32-bit Windows 10 x86 compatibility build; also runs under x86 emulation on Windows 10 on Arm |
| `ZZZ-v2.3.3-win-arm64.exe` | Native Windows ARM64 build |

No installer is required. Windows 10 or 11, .NET Framework 4.8, and the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) are required.

The WinGet community submission is under review in [microsoft/winget-pkgs#402023](https://github.com/microsoft/winget-pkgs/pull/402023).

## Highlights

- A redesigned lightweight visual system with layered surfaces, consistent radii, clearer focus states, and balanced contrast across light, dark, and grayscale modes
- Refined browser toolbar, address bar, horizontal/vertical tabs, status bar, and native start page, with **Compact mode** and **Auto-hide address bar/toolbar** options to maximize web page viewport
- Interface language selection for Simplified Chinese, Traditional Chinese, English, Japanese, Korean, Portuguese, Spanish, Russian, French, and German
- Horizontal or collapsible vertical tabs (with wheel scrolling and full-area icon clicking even when collapsed), favicons, tab context-menu reopen closed tab, live drag positioning, and smooth reorder motion
- Edge-style workspaces with persistent tab groups, create/rename/delete controls, switching, and move-to-workspace actions
- Event-driven, atomic non-private session journaling with an option to disable all recording
- Combined address and search box with history matches and live suggestions
- Grouped bookmarks, bookmark HTML import/export, and a customizable native start page, with cached site icons across tabs, bookmarks, and history
- Origin-isolated favicon caching prevents stale icons from leaking across navigations; unvisited bookmarks fetch the target site favicon directly and fall back to a plain site initial when none is trustworthy
- Per-pane zoom, in-page find, printing, full-page PDF, and MHT archive export
- F9 reading mode, application-wide grayscale mode, editable bookmark names, and a privacy-conscious About page
- A concise first-run terms prompt shown before any web process starts; acceptance is stored only in local settings
- Built-in translation, userscripts, configurable user agent, and web theme rendering
- Download manager with file size, progress, MIME type, timestamps, save path, and double-click open
- Optional external downloaders and media players, with a warning for cookie-authenticated resources
- DNT, GPC, Public-Suffix-List-aware third-party cookie blocking, document-start/frame-level WebRTC controls, and native-deny geolocation mocking
- Userscript `@grant`/`@connect` enforcement in both JavaScript and the C# broker, with isolated per-script authorization
- Userscript requests with WebView2 session cookies, progress/readystate events, abort/timeout support, a 64 MB in-memory response limit, and streaming background `GM_download`
- Built-in EasyList, EasyList China, CJX's Annoyance List, EasyPrivacy, and Adblock Warning Removal subscriptions, plus custom HTTPS lists and ABP rules
- Manual, daily, or weekly filter updates; ABP network and cosmetic filtering; and a page context-menu command for blocking an ad element
- WebView2 process recovery, runtime update notices, and event-driven atomic snapshots of non-private sessions
- Local AppData, portable, or custom browser-data storage
- DPAPI encryption for history, bookmarks, and workspace page lists, with automatic migration and best-effort scrubbing of the legacy plaintext history/bookmark files
- PowerShell-independent private-profile cleanup and an orderly WebView2 shutdown boundary for removable drives
- Complete UI resources for Simplified Chinese, Traditional Chinese, English, Japanese, Korean, Portuguese, Spanish, Russian, French, and German

## Private tabs

Use the main menu or press `Ctrl+Shift+N`. Private tabs use isolated WebView2 profiles and do not retain history, sessions, cache, cookies, or online search suggestions. The private profile follows the selected data root (`Data\Private` in portable mode), is protected by a current-user ACL and EFS when available, and is removed by a native cleanup worker that does not depend on PowerShell. Next-launch cleanup covers power-loss and system-crash leftovers. Files explicitly downloaded and bookmarks explicitly saved by the user remain persistent.

## Portable mode

Open **Settings → Backup → Data and cookie storage location**, select **Portable mode**, save, and restart. When moving the browser, copy `ZZZ.exe`, the `Data` directory, and `zzz-data-location.json` together.

On normal exit, ZZZ stops navigation, applies clear-on-exit choices, disposes all WebView2 controllers, and waits for browser child processes before the window disappears. Wait for the window to close completely before safely ejecting removable storage. No application can make an in-progress physical unplug or sudden power loss transaction-safe.

History and bookmarks are encrypted for the current Windows user, as are parts of the WebView2 profile. Protected data may therefore be unreadable under another Windows account or computer; export bookmarks to HTML before moving them across accounts.

## Shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+T` | New tab |
| `Ctrl+Shift+N` | New private tab |
| `Ctrl+W` | Close current tab |
| `Ctrl+L` / `Alt+D` | Focus address bar |
| `Ctrl+R` / `F5` | Reload |
| `Ctrl+P` | Print |
| `Ctrl+F` | Find in page |
| `Ctrl+Shift+W` | Close split view |
| `Ctrl+Shift+T` | Reopen the most recently closed tab |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Switch to the next / previous tab |
| `Ctrl+1`–`Ctrl+8` / `Ctrl+9` | Jump to that tab / the last tab |
| `Ctrl+D` | Bookmark or unbookmark the current page |
| `Ctrl+H` | Open the library (bookmarks and history) |
| `Ctrl+J` | Open downloads |
| Middle-click on a tab | Close that tab |
| `Alt+Left` / `Alt+Right` | Back / forward |
| `F9` | Toggle reading mode |
| `F11` | Full screen |
| `F12` | Developer tools, when enabled in Settings |

## Build

```powershell
dotnet build ZZZ.sln -c Release
```

The x64 single-file output is `ZZZ\bin\Release\net48\ZZZ.exe`. Managed dependencies and the matching x86, x64, or ARM64 WebView2 native loader are embedded in each single-file executable; the unused WebView2 WinForms assembly is excluded.

32-bit x86 compatibility build:

```powershell
dotnet build ZZZ\ZZZ.csproj -c Release -p:PlatformTarget=x86 -p:OutputPath=outputs\win-x86\
```

Microsoft does not provide an ARM32 WebView2 Runtime or loader. On Windows 10 on Arm, use the x86 build for 32-bit compatibility through system emulation, or the ARM64 build for native performance.

Native ARM64 build:

```powershell
dotnet build ZZZ\ZZZ.csproj -c Release -p:PlatformTarget=ARM64 -p:OutputPath=outputs\win-arm64\
```

## Support and license

- Issues: [GitHub Issues](https://github.com/zengjiangy/ZZZ/issues)
- License: [MIT License](LICENSE)
- Third-party components and data: [Third-party notices](THIRD-PARTY-NOTICES.md)
