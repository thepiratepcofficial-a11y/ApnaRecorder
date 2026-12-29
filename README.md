# ApnaRecorder — free HD screen recorder for Windows

A professional, lightweight screen recorder for Windows 10/11 that is
**completely free and open source**: no licence key, no subscription, no
watermark, no ads, no tracking, no registration. Record tutorials, classes,
gameplay or meetings in HD/Full HD MP4 with microphone + system sound, and
share the app with anyone.

## Features, one by one

Status is honest: **Stage 1** = in the current source, **Roadmap** = planned,
not built yet.

| Feature | Status |
|---|---|
| Record one monitor (auto-detected list with resolution/position) | Stage 1 |
| Record all monitors together | Stage 1 |
| Record a custom area (drag to select) | Stage 1 |
| Record one application window | Stage 1 |
| HD / Full HD / native resolution, scale down to 1080p/720p/480p | Stage 1 |
| 15 / 24 / 30 / 60 fps | Stage 1 |
| Quality presets: High / Balanced / Small file (bitrate scales with resolution+fps, so files stay small) | Stage 1 |
| Hardware H.264 encoding auto-detected by test-encode: NVIDIA NVENC → Intel Quick Sync → AMD AMF → Windows Media Foundation → software fallback | Stage 1 |
| MP4 (H.264 + AAC), fast-start for instant playback/sharing | Stage 1 |
| Microphone recording with device picker + volume | Stage 1 |
| System audio (speakers/headphones) via WASAPI loopback, device picker + volume | Stage 1 |
| Mic + system audio together, mixed, lip-sync corrected | Stage 1 |
| Mouse pointer on/off, sharp in the video | Stage 1 |
| Start / Pause / Resume / Stop (pause time is not in the video) | Stage 1 |
| Recording timer + status | Stage 1 |
| Global hotkeys: Ctrl+Shift+R start, Ctrl+Shift+P pause/resume, Ctrl+Shift+S stop, Ctrl+Shift+Z zoom | Stage 1 |
| Output folder choice + recent recordings list (double-click to play) | Stage 1 |
| Crash safety: recording is built from finished segments, so a crash does not corrupt everything | Stage 1 |
| Settings remembered (folder, quality, audio choices) | Stage 1 |
| Auto monitor-following (recording follows your mouse to another monitor) | Roadmap — Stage 2 |
| Mouse click highlight: small smooth ring, red = left click, blue = right click | Stage 1 |
| Zoom in/out during recording (Ctrl+Shift+Z, 1.5x/2x/3x, centered on mouse, optional follow) for big screens | Stage 1 (brief switch moment; smooth animated zoom in Stage 3) |
| Auto-minimize on start, tray icon, vertical side bar with timer + Pause/Zoom/Cam/Stop (hidden from the recording) | v0.3.0 |
| Webcam picture-in-picture in the same video, on/off during recording, auto-detect + test | v0.3.0 |
| Microphone and speaker auto-detect with one-click tests | v0.3.0 |
| Smooth GPU capture (Desktop Duplication) with GDI fallback - smooth mouse, low CPU | v0.4.0 |
| Gentle 1.5x zoom default + live zoom preview magnifier before recording | v0.4.0 |
| On-screen drawing (pen/line/box/oval, colours, undo/clear) from the side bar | v0.5.0 |
| Side bar icons + animated mic/speaker level bars | v0.5.0 |
| Faster capture engine (Windows Graphics Capture / Desktop Duplication) for high fps and games | Roadmap — Stage 3 |
| H.265 / AV1 options where hardware supports them | Roadmap — Stage 3 |
| Installer (Inno Setup script included) + free code signing | Roadmap — Stage 4 |
| Built-in basic editor: trim, cut, merge, extract audio, export MP4 | Roadmap — Stage 5 |
| Keyboard keystroke display | Considered only as an opt-in tutorial aid; passwords/sensitive input are never recorded |

## Download and use

1. Download **`ApnaRecorder-Setup.exe`** from the GitHub **Releases** page and
   install it (Start menu + desktop shortcut + uninstaller included).
   A portable `ApnaRecorder-windows-x64.zip` is also available: extract it
   anywhere and run `ApnaRecorder.exe` - but if Windows Smart App Control
   blocks `ffmpeg.exe` from the zip, right-click the zip > Properties >
   tick **Unblock** > OK, then extract again. The installer avoids this.
4. Pick monitor/area/window, check mic + system audio, press **Start**
   (or Ctrl+Shift+R). Videos save to `Videos\ApnaRecorder` by default.

Until free code signing is set up, Windows SmartScreen may warn on first run:
click **More info → Run anyway**. This is normal for new open-source apps.

## Build it yourself (free)

Needs the free [.NET 8 SDK](https://dotnet.microsoft.com/download):

```powershell
git clone <this-repo>
cd ApnaRecorder
./scripts/build.ps1
```

That publishes the app, downloads the LGPL FFmpeg build into `publish\ffmpeg`,
and creates `ApnaRecorder-windows-x64.zip`. Every push also builds the same
zip automatically on GitHub Actions (`.github/workflows/build.yml`), and
pushing a tag like `v0.1.0` publishes it as a GitHub Release.

## How it works

- **App:** C# / .NET 8 / WinForms — small, fast, no background services.
- **Video:** FFmpeg `gdigrab` capture → H.264 hardware encoder when available
  (auto-probed by actually test-encoding), OpenH264 software fallback.
- **Audio:** NAudio WASAPI — microphone capture + loopback system audio,
  silence-padded so quiet parts never drift out of sync, mixed with your
  volume levels into AAC.
- **Pause:** closes the current segment and starts a new one; segments join
  losslessly on stop.
- Full design, trade-offs and stage plan: [ARCHITECTURE.md](ARCHITECTURE.md).

## Licence

MIT — use it, share it, modify it, even commercially. Third-party components
(FFmpeg LGPL, NAudio MIT, .NET MIT) are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
