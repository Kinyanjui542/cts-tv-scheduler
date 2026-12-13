# CTS TV Scheduler

Offline-first television scheduler and playout automation for Cine Tunes TV. It schedules programmes at exact
Africa/Nairobi clock times and drives one or more vMix computers through the vMix HTTP API, so a channel can run
without an operator present. vMix does the playing; this app decides what plays and when.

## Status

| Piece | State |
|---|---|
| Scheduling core (daily, weekly, once, validity ranges, midnight crossing, conflict detection) | Built, covered by tests |
| SQLite storage (media, schedule, execution records, settings, logs) | Built, covered by tests |
| Automation engine (exact-time start, no duplicates, restart recovery, missed-event log, filler, Now Playing JSON) | Built, covered by tests |
| vMix client and playout driver (official API functions only, per-computer path mapping) | Built, tested against a mock vMix |
| Windows service host (runs 24/7, starts with Windows, auto-restarts, reads `schedule.json`) | Built, smoke-tested on Linux, Windows package built by CI |
| WPF dashboard: now/next, programmes, video library (`Dashboard\CtsDashboard.exe`) | Built, not yet tried on a PC |
| Back-to-back blocks and gap filler for 24/7 running | Built, not yet tried on a PC |
| 24-hour rundown with gaps and overlaps, play log CSV export | Built, not yet tried on a PC |
| On-screen Now / Next and coming-up titles using vMix title inputs | Built, not yet tried on a PC |
| Playlists, commercial breaks, ticker, EPG, WordPress sync | Later phases |

Not yet verified against a real vMix instance. See "Testing against real vMix" below.

## Layout

```
src/Cts.Core    scheduling, storage, automation engine (no vMix dependency)
src/Cts.VMix    vMix HTTP client and playout driver
src/Cts.Service Windows service host (CtsEngine.exe)
src/Cts.Dashboard WPF dashboard (CtsDashboard.exe), edits schedule.json
tests/Cts.Tests unit and integration tests (mock vMix over HTTP, fake clock)
```

## Install the engine on the vMix/broadcast PC

1. Open the latest successful run under the repo's Actions tab and download the `CtsTvScheduler-win-x64` artifact. Unzip it.
2. Edit `appsettings.json` in that folder: set each vMix computer's `Host` (and `Port`, default 8088), and add `PathMaps`
   if a vMix PC sees the media at a different path.
3. Right-click `install-service.ps1`, Run with PowerShell as Administrator. It installs the `CtsTvEngine` service, starts it,
   and creates `C:\ProgramData\CtsTvScheduler\schedule.json` from the example.
4. Edit `schedule.json` (media and programmes). Saving the file reloads the schedule within ~10 seconds; a broken file is
   rejected and the old schedule keeps running. Use full `HH:mm:ss` times.

Data lives in `C:\ProgramData\CtsTvScheduler` (database, schedule, `nowplaying.json`). Until the dashboard exists,
`schedule.json` is the source of truth: programmes removed from it are removed from the schedule.

## Build and test

Requires the .NET 8 SDK.

```
dotnet test tests/Cts.Tests/Cts.Tests.csproj
```

GitHub Actions runs the same on Windows and Linux for every push.

## How timing and recovery work

- Start times come from the wall-clock time for each date, never from adding up durations, so there is no drift.
- Every airing has a persistent event id (`entry@UTC-start`). An event is claimed in SQLite before any command is sent,
  so a restart or a repeated tick cannot start it twice.
- If the engine starts, or resumes from pause, inside a slot, it starts that programme at the correct position
  (vMix `SetPosition`). Older events that were skipped are logged as missed and never replayed.
  `RecoveryPolicy.SkipMissed` disables late starts.
- A missing media item or a failed vMix command is logged, and the configured filler (if any) plays instead.
- Filler also plays in gaps between programmes, once per gap.

## Testing against real vMix

1. In vMix, enable the Web Controller (Settings, Web Controller) and note the port (default 8088).
2. Put a short video on the vMix computer.
3. Point a `VMixClient.ForHost("<vmix-ip>")` at it, and call `GetStateAsync()` to confirm the connection.
4. Run a small console harness that schedules one programme a minute from now and watch vMix.

## vMix functions used

AddInput, Play, Pause, Restart, Cut, Fade (with Duration), RemoveInput, SetText, SetPosition, LoopOn,
OverlayInput1-4In / OverlayInput1-4Out. Inputs are tracked by GUID, not by input number.
