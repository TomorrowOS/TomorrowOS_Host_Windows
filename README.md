# TomorrowOS Host Windows

Windows host for the shared TomorrowOS runtime. One program launches either the built-in TomorrowOS player or a third-party application package. Branding and the launch choice are configuration in `%ProgramData%\TomorrowOSHost\launcher.json`.

## What starts

1. `TomorrowOS.Watchdog.exe` starts at sign-in and restarts `TomorrowOS.Host.exe` if that process exits.
2. The host reads `launcher.json`.
3. Runtime address empty means `https://tmr.sh/runtime`. The host reads `manifest.json` there and installs a newer runtime package. If the address cannot be reached, or the published version is not newer than 1.2.3, the host starts the runtime 1.2.3 shipped in `wwwroot/bundled-runtime`.
4. The runtime then opens the built-in player, or downloads and updates the third-party application whose source URL was saved at setup. An application source is the folder that serves `manifest.json` and a `.zip` package, the same contract as Tizen.

`brand.json` from a TomorrowOS CMS is still read by the built-in player or by a guest that connects to that CMS. It is not the host launcher configuration.

## Setup

Build everything and the shareable installer with one command:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`build\windows` then contains one folder per component and the installer:

| Path | Content |
| --- | --- |
| `host\` | `TomorrowOS.Host.exe` with its runtime files and `wwwroot` |
| `watchdog\` | `TomorrowOS.Watchdog.exe` (single file) |
| `uninstall\` | `TomorrowOS.Uninstall.exe` (single file) |
| `payload\` | Host, Watchdog and Uninstall together, exactly what Setup installs |
| `setup\` | Setup publish output |
| `TomorrowOS-Windows-Setup.exe` | The single file to give to other people |

`TomorrowOS-Windows-Setup.exe` contains the payload and needs nothing next to it. It installs to `C:\Program Files\TomorrowOS Host` by default, so Setup itself is not copied into the install folder. It also copies `TomorrowOS.Uninstall.exe` there and registers it under Windows Apps & features. The uninstaller stops the host and watchdog, removes autostart, restores the Windows settings Setup changed, and deletes the install folder and `%ProgramData%\TomorrowOSHost`.
The setup window saves:

- Runtime address. Leave it empty for `https://tmr.sh/runtime`.
- Built-in player, or a third-party application source URL.
- App name, logo URL, support text, and pairing text. These are drawn on the host boot screen. The built-in player's own CMS branding still comes from `brand.json`.
- Optional CMS address for the built-in player only.

Silent:

```bat
TomorrowOS-Windows-Setup.exe /silent /runtime "" /builtin /name "TomorrowOS"
TomorrowOS-Windows-Setup.exe /silent /app "https://example.com/menuzen/" /name "Menuzen" /support "Call the venue desk"
```

Setup registers `TomorrowOS.Watchdog.exe` for the current user. The target machine needs the WebView2 Runtime. The .NET runtime is included.

Ctrl+Shift+Alt+M asks for the maintenance passcode set during installation. The correct passcode writes `host.stop` and closes the host. Delete that file before the watchdog should start it again.

## Layout

| Path | Role |
| --- | --- |
| `shell/` | Host page, Windows `TomorrowOSHost`, runtime download, and application install |
| `TomorrowOS Runtime` 1.2.3 | Copied to `wwwroot/bundled-runtime` at build time |
| `TomorrowOS Windows/core` | Copied to `wwwroot/builtin` at build time |

Installed runtime packages and third-party packages are stored under `%ProgramData%\TomorrowOSHost\packages` and survive reboot.
