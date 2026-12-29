# ApnaRecorder — architecture and stage plan

## Decision (Stage 1)

| Layer | Choice | Why |
|---|---|---|
| Language/UI | C# .NET 8, WinForms | Lightweight, fast startup, easy single-file publish, runs well on low-end PCs (tested target: i5 4th-gen, 8 GB RAM, Windows 11). |
| Capture | FFmpeg `gdigrab` | Reliable on Windows 10/11, supports monitor rectangle, custom area, all-monitors virtual screen, single window (`hwnd=`), cursor on/off. No extra drivers. |
| Encoding | FFmpeg H.264, probed in order: NVENC → Quick Sync → AMF → Media Foundation → libx264 (if present) → OpenH264 | Hardware encoding keeps CPU free; the probe test-encodes so a listed-but-broken encoder is never chosen. |
| FFmpeg build | BtbN **LGPL shared** build, separate `ffmpeg` folder/process | Keeps the app MIT and freely shareable. GPL-only libx264/libx265 are absent by design; OpenH264 is the software fallback. |
| Audio | NAudio WASAPI: `WasapiCapture` (mic) + `WasapiLoopbackCapture` (system) | The correct Windows APIs; device enumeration for pickers; loopback silence is padded from the clock to prevent A/V drift. |
| Container | MP4, H.264 + AAC 160 kbps, `+faststart` | Plays everywhere, uploads everywhere. |
| Pause | Segment model: pause closes a segment, resume starts a new one, stop joins with stream copy | True pause with no re-encode, and crash safety as a bonus. |
| Licence | MIT (app) | Share with friends/users, even commercially. |

### Known Stage-1 limits (honest list)

- `gdigrab` is GDI-based: fine for desktop/tutorials at 30 fps, but heavy
  games and 60 fps Full HD can drop frames on low-end PCs. Stage 3 replaces
  capture with Windows Graphics Capture / Desktop Duplication (DXGI), which
  is GPU-accelerated. The engine boundary (`RecorderEngine`) is where that
  swap happens; UI and audio stay.
- Some GPU-accelerated or protected windows (DRM video, some games) can
  record black with any GDI capture. This is a Windows protection, not a bug
  to "fix" around.
- Window capture follows the window handle; if the window is resized
  mid-recording the picture is scaled to the size chosen at start.
- All-monitors recording uses the virtual-screen rectangle; monitors with
  very different scaling are recorded at physical pixels (PerMonitorV2 DPI
  awareness is on, so rectangles are correct).
- The app is unsigned until free SignPath signing is set up on the public
  repo; SmartScreen "More info → Run anyway" until then.

## Stages

1. **Stage 1 (current source):** monitor / all monitors / area / window,
   mic + system audio with volumes, cursor, quality/fps/resolution,
   hardware-encoder probe, pause segments, hotkeys, history, settings.
   Exit test: record on the owner's PC (i5 4th-gen, 8 GB) — 1080p30,
   mic + system sound in sync, small file, pause/resume joins cleanly.
2. **Stage 2:** auto monitor-following (poll mouse monitor; on change, close
   segment and start on the new monitor, pad/scale to a common canvas),
   countdown timer option, webcam picture-in-picture consideration.
   (Click highlight and zoom in/out were pulled forward into Stage 1 at the
   owner's request: transparent click-through overlay + low-level mouse hook
   for left/right click rings, and segment-based zoom centered on the mouse
   with optional follow re-centering. Smooth animated zoom needs Stage 3.)
3. **Stage 3:** Windows Graphics Capture / Desktop Duplication engine,
   zero-copy path to hardware encoders, H.265/AV1 where supported,
   long-recording stability (disk-space guard, segment auto-split option).
4. **Stage 4:** polished UI, Inno Setup installer (script included),
   SignPath free signing, auto-update check (opt-in, no tracking).
5. **Stage 5:** basic editor on the same FFmpeg core — trim/cut (stream copy
   where possible), merge, extract audio, resize/re-encode export.

## Performance defaults

- Balanced 1080p30 ≈ 5 Mbps → about 37 MB per 10 minutes.
- Small-file 720p30 ≈ 1.2 Mbps → about 9 MB per 10 minutes.
- Bitrate is computed from width × height × fps × quality factor, capped
  0.4–40 Mbps, so low-end and high-end PCs both get sane settings.
- Hardware encoder first means recording should cost only a few percent CPU
  on Quick Sync / NVENC machines.
