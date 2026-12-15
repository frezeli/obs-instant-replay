# OBS Instant Replay

Turns OBS Studio into an NVIDIA/AMD-style instant replay recorder for Windows. Press a key to save the last few minutes of gameplay. Each clip has separate audio tracks for the game, Discord, the mic and Spotify.

## Features

- One-click setup: installs OBS if needed, backs up your existing OBS settings, and writes a profile and scene collection for Instant Replay (game capture for VALORANT and FiveM/GTA, with the desktop as fallback).
- Picks a hardware encoder (NVIDIA, AMD or Intel) automatically.
- Hotkeys for Instant Replay on/off, save replay, start/stop recording, muting the mic (Ctrl+Shift+M), and Game/Desktop scenes.
- On-screen popups and short sounds when Instant Replay turns on or off, when a replay is saved, and when recording starts or stops.
- **Status icons (new in 0.1.1):** small icons stay in the top right corner, like NVIDIA's status indicator:
  - a green replay arrow while Instant Replay is on
  - a red dot while recording
  - a mic while OBS's Mic/Aux source is on (not muted)

  An icon only shows while its feature is on. The icons are click-through and never take focus. They don't show up in your clips or screenshots. Turn them off under Behaviour in the settings window.
- "Export for admins": right-click a clip, then **Send to → Export for admins** to get a copy without Discord audio.

## Install

Download `obs-instant-replay.exe` from the latest release and run it. Press **Set up** (or **Apply** if you've set it up before) to install. Apply restarts OBS so the new script loads.

## Build

Needs only Windows (it uses the .NET Framework C# compiler that comes with Windows):

```powershell
.\build.ps1
```

This writes `obs-instant-replay\obs-instant-replay.exe`.

## Command line

| Command | What it does |
| --- | --- |
| `obs-instant-replay.exe` | Settings window (first run sets everything up) |
| `obs-instant-replay.exe <clip.mp4>` | Export for admins (only the No Discord audio track) |
| `obs-instant-replay.exe --apply` | Apply saved settings without the window |
| `obs-instant-replay.exe --status` | Status icons (the OBS script starts this) |
| `obs-instant-replay.exe --status --test --capturable` | Status icons without OBS, visible in screenshots (for testing; reads `status.txt`) |
| `obs-instant-replay.exe --screenshot <png>` | Render the settings window to an image |

## Changelog

### 0.1.2

- New hotkey to mute/unmute the mic (default Ctrl+Shift+M, changeable in the settings window). A popup and the mic status icon show the new state.

### 0.1.1

- Status icons for Instant Replay, recording and the mic (top right, only shown while on).
- Popups now sit just below the status icons.
- New "Show status icons" option in the settings window.
