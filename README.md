# ApnaRecorder — free HD screen recorder for Windows

Current version: **0.8.3**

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
| Smooth zoom in/out (Ctrl+Shift+Z, 1.5x/2x/3x, centered on mouse, optional follow). The recording is never interrupted; the glide is added when you press Stop | v0.6.0 |
| Auto-minimize on start, tray icon, vertical side bar with timer + Pause/Zoom/Cam/Stop (hidden from the recording) | v0.3.0 |
| Webcam picture-in-picture in the same video, on/off during recording, auto-detect + test | v0.3.0 |
| Microphone and speaker auto-detect with one-click tests | v0.3.0 |
| Smooth GPU capture (Desktop Duplication) with GDI fallback - smooth mouse, low CPU | v0.4.0 |
| Gentle 1.5x zoom default + live zoom preview magnifier before recording | v0.4.0 |
| On-screen drawing (Ctrl+Shift+D): pen, highlight marker, line, arrow, box, oval, text, eraser, 4 thicknesses, 7 colours, undo/clear, mouse mode | v0.6.0 |
| Side bar icons + animated mic/speaker level bars | v0.5.0 |
| Scaling and colour conversion on the graphics chip, Windows Graphics Capture for single windows (Windows 11) | v0.6.0 |
| "Check my PC": test recording that measures smoothness and picks the best capture method | v0.6.0 |
| Microphone/webcam appear by themselves when connected; "Detect devices" explains what is wrong | v0.6.0 |
| H.265 / AV1 options where hardware supports them | Roadmap — Stage 3 |
| Installer (Inno Setup script included) | v0.5.0 |
| Free code signing | Prepared, see [docs/CODE-SIGNING.md](docs/CODE-SIGNING.md) |
| Webcam picture-in-picture for any camera (its real formats, DirectShow and Media Foundation), live preview; a camera problem never stops the recording | v0.6.1 |
| Side panel and drawing palette react to every single click and fit every screen and scaling | v0.6.1 |
| Live webcam picture on the screen while recording, exactly as in the video (not mirrored), never recorded twice; "View" button shows or hides it | v0.6.2 |
| Webcam background: blur or one colour, calculated on your PC, works without internet | v0.6.2 |
| Webcam picture small or medium; webcam movements in time with the voice | v0.6.2 |
| Microphone test records your voice and plays it back | v0.6.2 |
| Built-in basic editor: trim, remove parts, merge, extract audio, change size/quality, export MP4 | v0.6.0 |
| Editor with time line: split, cut, reorder, speed 0.1x to 10x, freeze frame, crop, turn, mirror, shapes 16:9 / 9:16 / 1:1 / 4:5 with bars, fill or blurred background | v0.7.0 |
| Editor: titles, lower thirds, credits (also Urdu), stickers, logo, video on top, dissolve / fade / wipe / slide, colour sliders, filters and own .cube tables | v0.7.0 |
| Editor: background music that gets quieter under the voice, voiceover, detach sound, fades; export MP4, MOV, GIF, M4A, MP3, WAV up to 4K. Unchanged parts are copied without quality loss | v0.7.0 |
| "Clear voice": removes noise, fuller and even voice; in recordings, microphone test and editor; works without internet | v0.7.0 |
| Editor: library with pictures (drag onto the picture or the time line), insert a video at any place, 13 transitions, templates, groups, time line zoom | v0.7.1 |
| Editor: blur or squares over a chosen area (password, face, number) | v0.7.1 |
| Mouse pointer moves evenly also when the PC is busy; own shape, colour, size or picture for the whole video | v0.7.2 |
| Webcam as wide box, rounded box, circle, oval or square, with border | v0.7.2 |
| Editor: extract, remove or replace the audio of a clip; audio files at any place | v0.7.2 |
| Editor: video and picture on top as circle, oval, square or rounded, with border and shadow; large transition buttons on the time line | v0.7.2 |
| Countdown 3 / 5 / 10 seconds before the recording (or none), the window minimizes by itself, Esc cancels | v0.7.3 |
| Only the chosen mouse pointer in the video, never a second one from Windows | v0.7.3 |
| Editor: every transition can also be seen where one recording was only cut; name and duration on the time line | v0.7.3 |
| Microsoft Store package, built automatically next to the installer | v0.7.3 |
| Recording starts at once: everything is tested in the background before and remembered | v0.7.4 |
| Screenshot: full screen, area or window, with delay, as PNG and in the clipboard; also while recording (Ctrl+Shift+X) | v0.7.4 |
| Editor: playing bar under the picture, thick yellow selection and large handles, preview without jumps on slow PCs | v0.7.4 |
| Editor: always answers, also on slow PCs and while a video is being saved; the preview is always sharp; progress with remaining time and Cancel | v0.7.5 |
| A webcam that hangs is started again by itself during the recording | v0.7.5 |
| The webcam never leaves the video: in every pause of the camera its last picture stays, and a busy PC no longer makes it vanish | v0.7.6 |
| Two ticks: side panel, drawing tools, live webcam window and countdown in the screenshot (on) and in the video (off) | v0.7.6 |
| The recording watches itself: when the picture stops, a message appears at once and the capture starts again; the sound goes on meanwhile | v0.7.7 |
| Slow PCs: fewer pictures per second by itself (60, 30, 20, 15) before the picture stops, and a note before the recording | v0.7.7 |
| New look: menu on the left with one page per subject, light or dark colours, "My videos" with Play and Edit; the editor has an icon bar, settings in boxes, a tool row, names and sound waves on the time line. Both fit small and large windows | v0.8.0 |
| A capture that is dead is ended and started again in a way that works on this PC; if nothing works, the recording stops, is saved and says so | v0.8.0 |
| Saving shows percent and time left, then "Video saved" with Play, Edit, Open video folder; level bars for microphone and PC sound; a webcam that freezes is opened again by itself; faster saving | v0.8.1 |
| The webcam is in the video exactly once, also in zoomed parts; side panel and drawing tools stay in front of every program on all monitors; the two switches are kept and only decide what is saved; pages scroll without jitter | v0.8.2 |
| The webcam is in the video exactly where its live window is, also when it is moved while recording; a custom area gets a frame and the rest of the screen is darker; a busy PC no longer ends with the slowest way to capture; less work for small PCs; smooth scrolling | v0.8.3 |
| Editor: save a project and go on later, more video lanes, blur that follows a moving thing, keyframes, green screen, automatic captions, silence removal, speed ramps | Roadmap |
| Keyboard keystroke display | Considered only as an opt-in tutorial aid; passwords/sensitive input are never recorded |

## System requirements

| | Minimum | Recommended |
|---|---|---|
| Windows | 10 64-bit, version 1809 | 11 64-bit |
| Processor | 2 cores / 4 threads, about Intel Core i3/i5 of the 6th generation or the same from AMD | 4 cores / 8 threads, Intel 8th generation, AMD Ryzen 3000 or newer |
| Memory | 4 GB (close the browser) | 8 GB or more |
| Graphics | In the processor, shared memory: Intel HD with Quick Sync, AMD Radeon. Current driver from Intel, AMD or NVIDIA. **No separate card needed** | The same, newer |
| Free disk space | 10 GB, hard disk is enough | SSD |
| Records | 1080p, 30 fps | 1080p, 60 fps |

These are estimates. "Check my PC" measures a PC exactly. On a slower one ApnaRecorder lowers size and pictures per second by itself, and
in the editor the preview shows fewer pictures per second and saving a video takes longer.

## Download and use

1. Download **`ApnaRecorder-Setup-v….exe`** from the GitHub **Releases** page and
   install it (Start menu + desktop shortcut + uninstaller included).
   A portable `ApnaRecorder-windows-x64.zip` is also available: extract it
   anywhere and run `ApnaRecorder.exe`.
2. Pick monitor/area/window, check mic + system audio, press **Start**
   (or Ctrl+Shift+R). After the countdown the recording begins; Esc cancels.
   Videos save to `Videos\ApnaRecorder` by default.

ApnaRecorder is not signed yet, so Windows SmartScreen can show a warning for a new version.
On Windows 11 PCs with **Smart App Control** switched on, unsigned programs do not run at all.
The installer checks this first and says so before it installs anything. Please leave the
protection as it is; signed versions are being prepared (see "Code signing policy").

## Build it yourself (free)

Needs the free [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
git clone <this-repo>
cd ApnaRecorder
./scripts/build.ps1
```

That publishes the app, downloads a ready-made LGPL FFmpeg build into `publish\ffmpeg`,
and creates `ApnaRecorder-windows-x64.zip`. Released versions use a much smaller
FFmpeg that is built from source by `scripts/build-ffmpeg-min.sh`. Every push builds
everything automatically on GitHub Actions (`.github/workflows/build.yml`), and
pushing a tag like `v0.1.0` publishes it as a GitHub Release.

## How it works

- **App:** C# / .NET 10 / WinForms — small, fast, no background services.
- **Video:** FFmpeg Desktop Duplication / Windows Graphics Capture (GDI as the last
  fallback) → H.264 hardware encoder when available
  (auto-probed by actually test-encoding), OpenH264 software fallback.
- **Audio:** NAudio WASAPI — microphone capture + loopback system audio,
  silence-padded so quiet parts never drift out of sync, mixed with your
  volume levels into AAC.
- **Pause:** closes the current segment and starts a new one; segments join
  losslessly on stop.
- Full design, trade-offs and stage plan: [ARCHITECTURE.md](ARCHITECTURE.md).

## Code signing policy

Releases are not signed yet. The project is preparing to use the free programme for open
source: code signing provided by [SignPath.io](https://signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

- Committers, reviewers and approvers: [thepiratepcofficial-a11y](https://github.com/thepiratepcofficial-a11y)
- Every release is built from this repository by GitHub Actions and approved by hand.

## Privacy

ApnaRecorder does not connect to the internet and sends no information to other systems.
Recordings and settings stay on your PC. The bundled FFmpeg is built without network support.
Full text: [docs/PRIVACY.md](docs/PRIVACY.md).

## Licence

MIT — use it, share it, modify it, even commercially. Third-party components
(FFmpeg LGPL, NAudio MIT, .NET MIT) are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
