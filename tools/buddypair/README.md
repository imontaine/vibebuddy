# BuddyPair for Windows

BuddyPair is an optional tray app for two VibeBuddy boxes. It sends Claude Code events to the first box and Codex events to the second. Each box needs its own USB data connection. A powered USB hub works with one PC port. Use stock firmware and leave the link ports disconnected.

## Install on Windows

1. Install [VibeBuddy for Windows](https://github.com/second-state/vibebuddy/releases) for the current user. Connect Claude Code and Codex, review the Codex hooks and trust them in Codex. Quit VibeBuddy from its tray menu. Keep it installed for its hook helper and voice packs.
2. Download the BuddyPair Windows x64 setup executable from this fork's Releases page. Run it on Windows 10 or 11 with .NET Framework 4.8. The installer is unsigned. Check the SHA-256 against the release checksum before running it.
3. Open BuddyPair from Start. Connect the Claude box first, then connect the Codex box and click **Refresh**. Select different USB devices for Claude and Codex, then choose **Save and start**. If both boxes are already connected, choose their assignments from the lists.
4. Right-click the tray icon and use **Blink this box** for each agent to confirm the mapping. To swap, use **Reassign boxes**, save, then quit and reopen BuddyPair.

The installer runs per user. It leaves the official app and login settings untouched. For automatic startup, disable the official app's launch at login and place a BuddyPair shortcut in `shell:startup`. To uninstall, quit BuddyPair and remove it in Windows Settings under Apps. USB assignments and local settings are retained for reinstalls.

## Build and test from source

Use 64-bit Windows, .NET Framework 4.8, PowerShell 7, a recent stable Rust toolchain and Visual Studio Build Tools with Desktop development with C++. Install VibeBuddy for the current user under `%LOCALAPPDATA%\Programs\VibeBuddy`. BuddyPair reads the installed voice packs.

From the root of this branch, run the following in PowerShell.

```powershell
Set-Location tools\buddypair
.\build.ps1 -WithService
.\test.ps1 -SoakSeconds 10
```

The build places the tray app, its .NET config and a private copy of the service in `build`. Run the build again with `-WithService` after changing the Rust code. Close BuddyPair before replacing a running build. Tests use synthetic device IDs, stock characters and separate loopback ports.

Run `.\build\BuddyPair.exe` and use the same setup steps above. To build an installer, stage the three runtime files beside `README.md` and `installer.nsi`. Include `LICENSE`, `LICENSE-ASSETS`, the Windows target's `THIRD-PARTY-APP.txt` from `tools/package-licenses.py` and a `SOURCE.txt` pointing to the matching fork release in a `licenses` subdirectory. Run `makensis installer.nsi` with NSIS 3.

## Using BuddyPair

Left-click the tray icon to open **Appearance**. Choose screen style, decoration, character, voice and volume for each box independently. Apply changes to the selected box. Mute silences agent announcements while preserving visual updates and the volume setting.

If detection fails, run `Get-PnpDevice -PresentOnly -Class Ports | Select-Object FriendlyName, InstanceId` in PowerShell. Enter the last segment of each USB device's instance ID manually. The picker saves these two IDs in `serials.txt` beside the executable. Keep this file private.

## Operation and privacy

The router listens on loopback port 7331 for Claude and Codex hooks. The two services use ports 7332 and 7333. Keep these ports local. If one service is down, its events never switch to the other box. To go back to the official app, quit BuddyPair first.

Codex permission reminders wait for [15 seconds of inactivity](../../docs/codex-adapter.md). A long auto-approved tool can still trigger one. Direct questions alert immediately.

Local state under `%LOCALAPPDATA%\BuddyPair`, device status, previews and logs can identify devices or projects. Keep these private along with saved characters and voice packs.
