# Spotify / Spicetify Launcher (C# / Avalonia)

A native Windows launcher for Spotify and Spicetify, written in C# on **Avalonia 11** (.NET 8). It launches plain Spotify or Spotify with Spicetify, checks that everything is healthy, repairs it when a Spotify update breaks it, keeps Spicetify up to date, and makes backups of your setup.

> Unofficial project. Not affiliated with or endorsed by Spotify or the Spicetify team.
> Vibecoded AI. Claude AI to be specific.

## Download

Get `SpotifyLauncher.exe` from the [latest release](https://github.com/Tester12-SR-24/spotify-launcher/releases/latest) and run it. It is self-contained, so no .NET install is needed.

The launcher checks that page for updates (Settings, "Launcher updates") and can update itself: it downloads the new exe, verifies its SHA-256 and restarts.

## Releases

Every push to `main` that changes more than documentation runs `.github/workflows/release.yml`. It builds the exe and creates the tag and release `v<Version>` from `SpotifyLauncher.csproj`. While the version number stays the same, the tag and exe move to the newest build.

## Development

With the .NET 8 SDK installed, run `dotnet run` in this folder.

## What it does

- **Home:** two launch cards (Spicetify, or plain Spotify), a health summary with a progress ring, and quick actions (verify, repair, back up, update or restore). While something runs, the health card turns into a live task card.
- **Activity:** a live feed of what the launcher is doing.
- **Backups:** your Spicetify folder (config, themes, extensions, custom apps) saved as zip files. Create, import, restore, show in folder, delete.
- **Settings**, saved the moment you change them:
  - *Launching:* hide the window after launching, ask before restarting Spotify, how long to watch Spotify after launch, extra Spotify launch flags such as `--disable-gpu`.
  - *Startup & tray:* start with Windows (hidden in the tray), also launch Spicetify at sign-in, keep running in the tray when the window is closed.
  - *Repair & updates:* repair automatically, keep Spicetify up to date, how often to check for updates, pause Spotify's own updates.
  - *Backups:* automatic safety backups, how often, how many to keep, backup folder.
  - *Appearance:* calm mode, which keeps the background still.
  - *Launcher updates:* automatic check, check now, update and restart.
  - *Maintenance:* reinstall Spicetify or Spotify, export diagnostics, open the Spicetify folder, view the log, reset all settings.

### Notes on a few settings

- **Start with Windows** adds a per-user entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` that runs `SpotifyLauncher.exe --tray` (plus `--run spicetify` if that option is on). Turning it off removes the entry. If you move the .exe, switch it off and on again.
- **Tray mode** (on by default): closing the window hides it. The tray icon opens it, and its menu can launch Spicetify or plain Spotify, or quit. Scheduled backups and update checks only happen while the launcher is running.
- **Shift-click** a button that would ask for confirmation (delete or restore a backup, reinstall, reset) to skip the question.
- **Pause Spotify's own updates** denies your Windows account write access to `%LOCALAPPDATA%\Spotify\Update` using `icacls`, so Spotify cannot stage an update. Turning it off removes that rule. You are asked before it is turned on.
- **Extra launch flags** are stored in Spicetify's own config (`spotify_launch_flags`), so they also apply if you run `spicetify` yourself.
- The launcher also keeps a small private record of launches and repairs. It is only used inside the diagnostics export.

## How the engine keeps Spotify and Spicetify working

Updates are checksum-verified and rolled back if the new version does not work here. Repairs take a snapshot of Spotify's files first and restore it if the repair fails. A crash guard remembers Spotify and Spicetify version pairs that crashed. Switching between plain Spotify and Spicetify is automatic.

## Command line

```
SpotifyLauncher.exe --run spicetify     open and launch Spicetify straight away
SpotifyLauncher.exe --run vanilla | verify | repair | backup | update
SpotifyLauncher.exe --tray              start hidden in the system tray
```

## Layout of the source

```
Engine/        the brains (no UI): Core.cs, CoreFlows.cs, Service.cs, Sys.cs, Backups.cs, Snapshots.cs, ...
ViewModels/    what the window binds to
Views/         MainWindow.axaml (+ code-behind: dark title bar, hide-while-working, file pickers)
Styles.axaml   button, tab, switch and animation styles
Program.cs     entry point, single instance (mutex + named pipe)
```

## Where things live

| | |
|---|---|
| Spicetify CLI | `%LOCALAPPDATA%\spicetify` |
| Spicetify config, themes | `%APPDATA%\spicetify` |
| Launcher settings | `%APPDATA%\SpotifyLauncher` |
| Log, downloads, repair snapshots | `%LOCALAPPDATA%\SpotifyLauncher` |
| Backups, diagnostics | `Documents\Spotify Launcher` |
