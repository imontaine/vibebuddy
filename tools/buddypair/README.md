# BuddyPair for Windows

BuddyPair is an optional tray app for two VibeBuddy boxes. It sends Claude Code events to the first box and Codex events to the second. Each box needs its own USB data connection. A powered USB hub works with one PC port. Use stock firmware and leave the link ports disconnected.

## Build and test

Use 64-bit Windows, .NET Framework 4.8, PowerShell 7, a recent stable Rust toolchain and Visual Studio Build Tools with Desktop development with C++. Install VibeBuddy for the current user under `%LOCALAPPDATA%\Programs\VibeBuddy`. BuddyPair reads the installed voice packs.

From the root of this branch, run the following in PowerShell.

```powershell
Set-Location tools\buddypair
.\build.ps1 -WithService
.\test.ps1 -SoakSeconds 10
```

The build places the tray app, its .NET config and a private copy of the service in `build`. Run the build again with `-WithService` after changing the Rust code. Close BuddyPair before replacing a running build. Tests use synthetic device IDs, stock characters and separate loopback ports.

## Assign the boxes

1. In the official app, connect Claude Code and Codex. Review and trust the VibeBuddy hooks in Codex. Quit VibeBuddy from its tray menu and disable its automatic startup if using BuddyPair at login.
2. Connect one box at a time and run the command below to identify each USB serial. Look for the new USB serial device and take the last segment of its instance ID.

   ```powershell
   Get-PnpDevice -PresentOnly -Class Ports | Select-Object FriendlyName, InstanceId
   ```

3. Create `build\serials.txt` with exactly two lines. Put the Claude serial on the first line and the Codex serial on the second. Each must be a distinct string of 6 to 32 hexadecimal digits. Keep this file private.
4. Connect both boxes and launch `.\build\BuddyPair.exe`. Right-click the tray icon and use **Blink this box** for each agent to confirm the mapping. Restart after editing the serials.
5. Left-click the tray icon to open **Appearance**. Choose screen style, decoration, character, voice and volume for each box independently. Apply changes to the selected box. Mute silences agent announcements while preserving visual updates and the volume setting.

## Operation and privacy

The router listens on loopback port 7331 for Claude and Codex hooks. The two services use ports 7332 and 7333. Keep these ports local. If one service is down, its events never switch to the other box. To go back to the official app, quit BuddyPair first.

Codex permission reminders wait for [15 seconds of inactivity](../../docs/codex-adapter.md). A long auto-approved tool can still trigger one. Direct questions alert immediately.

Local state under `%LOCALAPPDATA%\BuddyPair`, device status, previews and logs can identify devices or projects. Keep these private along with saved characters and voice packs. The repository contains source only. To run at sign-in, place a shortcut to the built app in `shell:startup`.
