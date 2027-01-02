# ApnaRecorder — architecture and stage plan

## Decision (Stage 1)

| Layer | Choice | Why |
|---|---|---|
| Language/UI | C# .NET 10, WinForms | Lightweight, fast startup, easy single-file publish, runs well on low-end PCs (tested target: i5 4th-gen, 8 GB RAM, Windows 11). |
| Capture | FFmpeg `ddagrab` (Desktop Duplication), `gfxcapture` (Windows Graphics Capture), `gdigrab` as last fallback | The first method that really records a test clip is used, or the winner of the smoothness test. See "Capture paths". |
| Encoding | FFmpeg H.264, probed in order: NVENC → Quick Sync → AMF → Media Foundation → libx264 (if present) → OpenH264 | Hardware encoding keeps CPU free; the probe test-encodes so a listed-but-broken encoder is never chosen. |
| FFmpeg build | Own minimal **LGPL** build (`scripts/build-ffmpeg-min.sh`), separate `ffmpeg` folder/process | About 25 MB instead of 150+ MB. Keeps the app MIT and freely shareable. GPL-only libx264/libx265 are absent by design; OpenH264 is the software fallback. |
| Audio | NAudio WASAPI: `WasapiCapture` (mic) + `WasapiLoopbackCapture` (system) | The correct Windows APIs; device enumeration for pickers; loopback silence is padded from the clock to prevent A/V drift. |
| Container | MP4, H.264 + AAC 160 kbps, `+faststart` | Plays everywhere, uploads everywhere. |
| Pause | Segment model: pause closes a segment, resume starts a new one, stop joins with stream copy | True pause with no re-encode, and crash safety as a bonus. |
| Licence | MIT (app) | Share with friends/users, even commercially. |

### Capture paths (`CaptureCommand.cs`)

| Method | Path | Used for |
|---|---|---|
| GpuDirect | ddagrab → `scale_d3d11` (NV12) → encoder | NVENC, AMF, Media Foundation |
| GpuCopy | ddagrab → `scale_d3d11` (NV12) → `hwdownload` → encoder | Intel Quick Sync, webcam overlay |
| WgcCopy | gfxcapture → same as GpuCopy | single windows and fallback on Windows 11 |
| WgcConvert | gfxcapture → `hwdownload` (BGRA) → `scale` → encoder | Windows 11 with a graphics chip that cannot convert (Intel HD 520) |
| CpuConvert | ddagrab → `hwdownload` (BGRA) → `scale` → encoder | drivers without a video processor |
| Gdi | gdigrab → `scale` → encoder | everything else |

**Why Quick Sync has no zero-copy path.** `hwmap=derive_device=qsv` needs frame pools
without a fixed size, and FFmpeg only supports those with a oneVPL 2.9+ driver. 4th-gen Intel uses the
old Media SDK driver (1.x). Forcing a fixed pool (`extra_hw_frames`) is worse: ddagrab
textures are render targets, for which FFmpeg passes no slice number to the driver, so
it could encode the wrong picture. GpuCopy moves 3 MB instead of 8 MB per 1080p frame and does
no pixel work on the CPU.

### Rules that keep the mouse smooth

- No low-level mouse hook. Windows waits for a hook on every mouse movement of the whole PC.
- No full-screen overlay while recording. Click rings are 48 x 48 windows that exist for 0.55 s.
- Nothing that waits for Explorer or a disk runs on a fast UI timer.
- FFmpeg opts out of Windows 11 power throttling; `av_usleep` uses the high-resolution timer
  (patch 0001). Normal sleeps are rounded to about 15.6 ms, almost one whole frame at 60 fps.

### Mouse pointer (`Pointers.cs`, FFmpeg patch 0004)

- The capture leaves the pointer out. Our filter `apnapointer` reads its place 250 times a second in an own thread, makes the frame
  rate constant, and paints the pointer where it was at the exact time of each picture. Pictures that the capture repeats
  get a new pointer place too. Before, the pointer was as uneven as the capture (up to half a picture).
- It works in normal memory (NV12, YUV420P), so `GpuDirect` is only used when no pointer is recorded.
- An own look is a raw BGRA file in `%AppData%\ApnaRecorder`; FFmpeg is started in that folder because paths in filters are hard to quote.
- `Ffmpeg.CheckPointerAsync` tests the filter first. If it does not run, the capture paints the pointer as before.
- **Never a second pointer.** With Desktop Duplication Windows may paint its own pointer into the desktop image; then a
  picture of it stays at one place until something changes there. Only Windows Graphics Capture promises a screen without
  the pointer, so it comes first when we paint the pointer (Windows 11). Patch 0005: `gfxcapture` fails when the pointer
  cannot be left out, and `ddagrab` writes `pointer-in-picture` when Windows paints it; then `CaptureCommand.PointerInPicture`
  avoids Desktop Duplication from the next recording on. After the first picture of every part, `ScreenRefresh` makes
  Windows paint the whole screen once more (not needed with Windows Graphics Capture).

### Microsoft Store package (`StorePackage.cs`, `scripts/build-msix.ps1`)

- The same published files as in the installer, packed as MSIX with full trust. Windows would redirect new files in AppData to a place that
  Notepad cannot see, so inside a package `StorePackage.DataFolder` is the LocalState folder of the package.
- `ApnaRecorder.exe --check <file>` writes package name, data folder and FFmpeg path. The build installs the test package and reads them.

### Start of a recording (`Countdown.cs`)

- Click > window minimized > countdown > capture. Everything that takes time is done before the click: `MainForm.PrepareAsync` looks every 1.5 s
  whether the chosen settings are known, and tests them in the background if not. `StartCache` keeps the answers on disk (`prepared.txt`): encoder,
  capture method, pointer filter, camera list and camera mode. They count for the same app version, Windows, FFmpeg, graphics cards and monitors.
- A second-best answer (or a failed pointer test) is tested again once after each start of the app, never while the user waits.
- If a recording does not start with the known answers, they are thrown away and everything is tested once more.
- `RecorderEngine.StartAsync(settings, ready)`: the webcam wakes up during the countdown. `ready` shows "Preparing..." only when a test is still running.
  Neither the number nor our window is in the video. Cancelling throws `OperationCanceledException`; a part that has begun is deleted (`Discard`).
- The recording report has the times: click to countdown, end of the countdown to the first picture, click to recording, and each test.

### Preview player (`EditorPreview.PlayAll`)

- Up to two seconds of pictures are made ahead. If they do not come fast enough, picture, sound and red line wait together. Before v0.7.4 late
  pictures were left out: on a PC that made fewer than 30 a second everything after the first moment was left out, so a transition was never seen.
- If the PC is too slow, it goes on with half or a third of the pictures per second (`Every`), never with smaller ones; with time to spare the next
  playback has more again. v0.7.4 made the pictures smaller, kept that for all later playbacks and did not ask for a sharp one when it stopped.
- **The window must get time for clicks.** Windows gives a program its posted messages before mouse and keyboard. In v0.7.4 every picture was
  posted as soon as the one before was painted; when painting took longer than 1/30 s no click ever arrived and Windows said "not responding"
  until the playback ended. Now `Display` posts the next picture only after the window had half the painting time for other things.
  Do the same for anything that comes many times a second, or let the window ask with a timer (`CameraWindow`): timers are served last.
- `Stop` does not wait: the FFmpeg programs end on another thread, and the next playback waits for the one before.
- The window gets only the newest picture (`Display`) and paints picture, playing bar and red line at once (`Update`). `TimelineView` keeps
  everything except the red line in a bitmap, so moving the line costs almost nothing.

### Saving beside the window (`EditorForm.SaveAsync`)

- An edit (`EditState`) never changes, so a video is made from the state at the beginning while the user goes on. Nothing is switched off.
- Everything that can wait for the disk or for FFmpeg runs in `Task.Run`, including renaming and cleaning up. `Ending` has what is not over yet.
- These FFmpeg programs have a lower priority than the windows, end together with the app (`SystemInterop.EndWithApp`, a Windows job), and count as
  failed when their time does not move for two minutes. Then the software encoder takes over.

### Notes about problems (`Diary.cs`)

- A timer of the window and a thread notice when the window does not answer for 1.5 s, and for how long. This, a preview that was given up, failed
  saving and unexpected errors stand at the end of "Last recording report", without file names.

### Screenshot (`Screenshot.cs`)

- `SetWindowDisplayAffinity` decides for the video and for screenshots at once, but the user has a tick for each. Screenshot yes, video no: the panels paint
  themselves into the picture with the same code (`FloatingPanel.PaintInto`). Video yes, screenshot no: they are left out of both for the tenth of a
  second the screenshot takes (`WhileHidden`). Short messages (`NotePanel`) are in neither.
- GDI copy of the screen. Area and window are chosen on a still picture that is excluded from capture, so it is not in a running recording.

### Transitions between equal pictures (`EditorGraph.Mix`)

- After a cut inside one recording both sides show the same screen. A crossfade, wipe, circle or dissolve between two equal
  pictures cannot be seen. When both clips come from the same file, the crossfade gets darker in the middle, wipes get a
  bright line, circle and dissolve go through black. The length stays the same, preview and export use the same graph.
- The tests use the real mix with a webcam pipe (`ProbeCaptureAsync`). `Ffmpeg.Ways` is the order for this PC; a way that failed is left out for
  30 days (`StartCache` kind "bad"), "Check my PC" forgets that. "+plain" is the webcam mix without patch 0007.
- `FindCaptureMethodAsync` tries every method twice and never remembers a slow one, so one failed test cannot slow down a whole day.

### A busy PC is no broken PC (since v0.8.3)

- Until v0.8.2 a way to capture that timed out once was left out for 30 days. On the owner's PC (HD 520) the tests ran while everything was slow (even an empty FFmpeg run took over 20 s), and the PC was left with GDI, the heaviest way.
- Now `Ffmpeg.IsCalmAsync` first runs the smallest FFmpeg command and waits until that is quick. A timeout counts only on a calm PC and only after 4 times (`MarkLate`); an error still counts at once (`MarkBad`). A result from a busy PC is tested again in the background.
- A start never waits longer than 4 s for tests (`RecorderEngine.FindMethodAsync`). Then it begins with GDI, and `ImproveAsync` looks for a lighter way during the recording and changes to it with `ReplaceAsync`. Tests during a recording never count a timeout.
- `PcFit.Small` (4 threads or fewer): blur goes back to "As it is" once; chosen again it stays (`BlurAnyway`). Never do that in a running recording: the room would suddenly be seen.
- PCs with 4 threads or fewer: FFmpeg has normal priority, GDI starts with 20 pictures per second, and the person in the webcam is looked for 9 times a second.

### Place of the webcam

- `RecordingSettings.WebcamPlace` (0 to 1 of the free space) is the only truth; `CaptureCommand.WebcamBox` and `CameraWindow` both use it.
- Moved while recording: `RecorderEngine.PlaceWebcam` sends `C` commands to the running FFmpeg (`overlay`, x and y) for a moment 0.8 s ahead in time of the video. FFmpeg reads one command per 0.2 s (`-stats_period`), and both have to be there before that picture. `Segment.Boxes` has every place with its time, and `ZoomRenderer` needs them.
- `CameraWindow` is a layered window. The camera thread hands the pictures to Windows itself (`UpdateLayeredWindow`), so the live picture goes on when the window thread is busy.
- `AreaFrame`: windows beside the recorded area, never over it, so they cannot be in the video.

### A recording that watches itself (`RecorderEngine.WatchAsync`, `PcFit.cs`)

Before v0.7.7 a slow PC could stop recording pictures while the timer ran on. `ddagrab` and the pointer filter fill each missing picture
with a repeated one, which costs time too, so a PC that is a little too slow falls behind more and more until nothing comes.

- Four times a second: does the file grow (`out_time` of FFmpeg)? How far is it behind the clock? How many pictures come from the screen
  (`setpts` prints the clock for every 15th one)?
- **Too slow** (more than 2.5 s behind, or less than 75 % of the pictures) for 6 s: 60 → 30 pictures per second; below 30 after 12 s → 20 → 15.
  After 90 s without trouble back to 30, at most twice. The size stays, or the parts could not be joined.
- **Webcam that repeats one picture** for 4 s (`CameraFeed.LookForFreeze`): a sensor has noise, so equal bytes mean that the camera hangs. It is opened
  again, at most twice until it moved for 20 s, because a covered lens or a virtual camera may stand still on purpose.
- **Dead capture** (since v0.8.0 never taken for a slow PC): the file does not grow for 3 s, or no picture comes from the screen any more
  although the file grows. The second case exists because FFmpeg repeats the last picture for ever while the webcam goes on. Message, side panel
  and tray; after 5 s the process is ended (`KillAsync`) and a new one started; the third time in 5 minutes with another capture method.
- `ReplaceAsync` tries at most 6 times: the same way, the way that already worked in this recording (`_proven`), then the next ones, from the third
  on without the webcam. After that `GaveUp`: the clock stands still, `MainForm` stops, saves and says it. A locked PC is no failure.
- A new part counts only when a picture of it is in the file (`WaitForFirstFrameAsync`). Switching the webcam keeps the old part until then.
- `ReplaceAsync`: the new part starts first. The old one is ended at the moment of the new first picture, and its sound runs until then.
  So nothing of the voice is lost, and the last picture stays in the gap. Without sound the gap is left out.
- All files count time in 1/15360 s (`CaptureCommand.TimeScale`), or parts with 60 and 20 pictures per second cannot be joined by copying.
  The sound of the parts is joined as WAV and encoded once: each AAC piece begins with about 20 ms of silence.
- `PcFit.Fps` is asked before the recording: the limit of the last 14 days, the result of "Check my PC", or the rule "no graphics chip for the
  conversion, 4 threads or fewer, 1080p: 30". The main window shows it under the quality row.
- While a slow PC records, videos that the editor is saving wait (`Ffmpeg.HoldExports`, the FFmpeg program is suspended).
- Patch 0007 and `-thread_queue_size 16` (only with a webcam): FFmpeg 7 and newer pauses an input while the filters wait for another one, and
  keeps only 2 pictures per queue. The screen always waits about 0.1 s for the webcam, so the capture was paused again and again:
  24 % of the pictures at 60 per second, 56 to 67 % at 30, on any PC. Editing and saving work as before, they do not use the option.
- Patch 0006: `scale_d3d11` tries again without `D3D11_BIND_VIDEO_ENCODER`, and `gfxcapture` gives Windows 6 s instead of 1 s to start.

### Webcam

- **The pipe is never more than 0.3 s late** (since v0.7.7). Its pictures are a Matroska stream with a time each (`CameraStream`), so old ones can be
  left out. Before, FFmpeg counted them, all had to be sent, and the webcam came up to 220 s late.
- **Once there was a picture there always is one.** In a pause, a hang or while the camera is opened again the last one stays (`CameraFeed.Latest`, `At`).
  Only when the user hides the room while the camera stands still, the old picture with the room is taken away (`MustHide`).
- Three things made it come and go before v0.7.6. `CameraPipe` sent an invisible picture whenever FFmpeg was more than 0.3 s late, which a slow PC is
  all the time. The watchdog opened the camera again after 3 s and removed the picture meanwhile. And the camera was read on the shared threads
  of .NET; when those were all waiting for FFmpeg messages a healthy camera looked as if it hung. Now it has its own thread, and `Program` asks for 32 shared ones.
- `CameraFeed` keeps about 1.5 s of pictures with their times, so a late FFmpeg still gets the picture that belongs to the sound.
- Watchdog: 8 s without a picture, 16 s after another hang; time in which the whole PC stood still does not count. The same camera format
  is tried again first. Every pause over 1 s, every opening and a summary are in the recording report.
- The state shown to the user is "on" in the first 5 s of a pause, then "Wait..." with a small sign in the live window (not in the video), after 20 s a message.
- `CameraWindow` looks for a new picture with a timer. Before v0.7.5 each picture sent a message; one lost message stopped the picture for good.
- The outline (`CameraLook.Shape`) is the alpha channel of the pictures in the pipe. It decides the picture size, so it is fixed while recording.

`CameraFeed` runs the camera apart from the screen recording and always holds the newest picture.
It reads the camera's real modes, tries the best ones through DirectShow (a small second FFmpeg), then the
camera's default, then Media Foundation (`MediaFoundationCamera`; FFmpeg has no Media Foundation camera input).
`CameraPipe` gives the recording FFmpeg pictures through a named pipe at twice the video frame rate (at most 60), an
invisible one while there is no camera. So a busy, slow or unplugged camera cannot block the recording.

**Delay.** A camera picture arrives later than the movement it shows (exposure, USB, decoding), screen and sound do
not. `CameraPipe.CameraDelay` (110 ms) puts each picture that much earlier into the video; FFmpeg holds the screen
pictures back meanwhile. They wait in normal memory: with a webcam `scale_d3d11` and `hwdownload` run inside the
capture source, because ddagrab owns only 8 GPU pictures and would stop when all of them wait. `CameraFeed.At` evens
out arrival jitter so no picture is shown twice or skipped.

**Background.** `CameraEffect` finds the person with `PersonMask` (Google's selfie segmentation network, 216 KB
resource `person.model`, own SIMD code, no AI library), then blurs or colours the rest. It runs on its own
thread and always takes the newest picture. If it ever fails the whole picture is covered, never the plain room shown.
`scripts/convert-person-model.py` made `person.model` from the original file.

**Preview.** `CameraWindow` gets the same finished pictures as the pipe (`RecorderEngine.CameraPicture`), so preview and
video cannot differ. It is a `FloatingPanel`: no focus, excluded from capture. Nothing is mirrored anywhere.

### Panels and focus

Floating windows (`FloatingPanel`, `LayeredSurface`) must not use `TopMost = true` or `Form.Show` for windows
that appear on their own: Windows Forms calls `SetFocus` for every TopMost form it shows, and a normal button
that loses the focus while pressed forgets the click. They use the window style WS_EX_TOPMOST instead. Panel
buttons are painted, not controls, and act on mouse down.

### Zoom

The capture always records the full picture. `RecorderEngine` stores only time and place of each
zoom. On Stop, `ZoomRenderer` cuts the video at key frames around the zoomed ranges,
renders only those with `zoompan` (pieces of about 10 seconds side by side, because the filter uses one core), and joins everything with stream copy. The parts must have the same
H.264 header (`Mp4File.AvcConfig`); if they do not, the whole segment is rendered.

### Saving a recording quickly

- Only the pieces with a zoom are made again (`ZoomRenderer`), in pieces of about 10 s. The others are copied. Copied and new pieces have to be decoded in the
  same way; `Mp4File.SameDecoding` ignores what does not matter for that (notes for the player, level). Before v0.8.1 any difference made the whole video again.
- The first pieces are made with and without reading the video by the graphics chip; the quicker way is kept (`StartCache` "zoomread").
- The noise network is the slow part of the sound, so `VoiceCleaner.CleanAsync` cuts the voice into up to 4 pieces, which fit to the sample.
- A recording of one part: its sound is encoded while the zoom is made, and the end only copies.

### Look of the windows (`Ui.cs`, `Icons.cs`, `MainLayout.cs`)

- All parts are own small controls of WinForms (`FlatButton`, `Toggle`, `FlatCombo`, `FlatSlider`, `PickCard`, `CardPanel`, `PagePanel`), no extra library.
  Sizes are written for 100 % and multiplied with `Dpi()` when they are placed, so nothing is scaled twice.
- `MainForm.cs` has what the window does, `MainLayout.cs` how it looks. `Ui` has the light and dark colours, `EditorUi` those of the editor, which is always dark.
- Width of a text: always `Ui.Wide`. `TextRenderer.MeasureText` with `EndEllipsis` and no size gives the width of the shortened text. Mono does not do that,
  real Windows Forms does, so test the layout there (any self-contained Windows Forms program has the runtime, it also runs under Wine).
- While a page scrolls, one picture of it moves (`PagePanel.Moving`) and the real controls stay where they are; when it stands still they are put behind the picture, painted, and it goes away. Each control is a window of its own, and on a slow PC they were seen moving one after the other. The picture is painted with the same code through a buffer like theirs (`AsOnScreen`), so it is equal in every point. A new kind of control on a page has to work there too: `InvokePaint`, or an own `PaintAll` like `FlatCombo`.
- The live webcam window (`CameraWindow`) is never recorded, whatever the switch says: FFmpeg already puts the webcam into the video. In zoomed parts `ZoomRenderer` fills the place of the recorded webcam with the colours beside it before it zooms, else the webcam is there a second time, larger.
- `FloatingPanel.KeepInFront` (about once a second) puts the panels back in front when another program covers them. Windows that stay stronger, such as the start menu, are remembered and left alone. `DrawOverlay` covers all monitors.
- `PagePanel` scrolls by itself. Do not use `AutoScroll` for pages: it scrolls sideways when a control is a little too wide, and when the focus moves.
- `SavePanel` lies over the recorder (and the editor) while a video is saved. `SaveClock` makes one percent number of the works that run side by side
  (zoom, sound) and after them (writing); it learns their speed and `StartCache` keeps it ("speed").
- `SoundLevels` opens the microphone only for the page "Sound" and closes it for a recording.
- Icons are SVG paths drawn with GDI+, no icon font (Windows 10 does not have the newer one).
- `Waveform` reads each sound once, one after the other with idle priority, 50 values per second. `TimelineView` paints it.

### Editor

- `EditorCore`: the edit is one immutable `EditState` (clips, overlays, sounds). Every action makes a new one; undo is the state before.
- Clips and items have an `Id` and a `Group`. `TimelineView` keeps the selected ids; `Selected` is the one whose settings are shown.
  Whoever makes two clips out of one gives the second a new `Id`.
- `EditorLibrary` / `EditorTemplates`: tiles on the left. They are dragged with captured mouse, not with Windows drag and drop;
  `EditorForm.DragItem` decides what happens over the picture (`SetGhost`) and over the time line (`Hint...`).
- Blurred areas are calculated by FFmpeg (`EditorGraph.AddBlur`), in preview and export, above videos and below text. The area is
  made very small first, so the hidden content is really gone and cannot be sharpened back.
- `EditorShape`: outline, border and shadow of videos and pictures on top, calculated from the distance to the edge. Also used for the webcam.
- `EditorGraph`: turns any part of the time line into FFmpeg inputs and filters. Preview and export both use it, only the size
  differs, so they look the same. Every lengthening filter (`apad`, `tpad`, `loop`) has a limit: endless ones sometimes never finished.
- `EditorDraw`: text, stickers and images are painted by Windows (all languages, right-to-left too) and laid over the video.
- `EditorLook`: all colour settings become one 25x25x25 colour table (`lut3d`).
- `EditorPreview` / `PreviewScreen`: FFmpeg delivers pictures in exactly the screen pixels of the preview, at most 30 fps;
  they are painted without scaling. The clock follows the speaker.
- `EditExport`: parts that equal the original are copied from key frame to key frame (`Mp4File.KeyFrames`), the rest is calculated in
  pieces, several at once. Copied and calculated pieces must have the same H.264 header, otherwise everything is calculated.

### Clear voice

`VoiceCleaner` is one filter chain with RNNoise (`arnndn`, weights in `voice.rnnn`). For recordings it runs once when saving, so it costs
nothing while recording; the untouched microphone file is not kept.

### Several graphics cards

`SystemInterop.FindOutput` finds the card a monitor is connected to; ddagrab and gfxcapture get its number (`adapter`, our FFmpeg patch 0003).
Without it, laptops with two cards could fall back to the slow GDI capture.

### Messages while recording

Never use Windows notifications while recording: they appear in the video, and behind the webcam preview. `NotePanel` is not recorded.
`RecorderEngine` writes facts about the last recording to `%AppData%\ApnaRecorder\last-recording.txt`; nothing is sent anywhere.

### Sound sync

The first captured frame prints its clock time (`setpts` with `print(time(0))`). Sound is
delayed or trimmed against that moment, not against the start of the FFmpeg process.

### Known limits

- Protected windows (DRM video) are recorded black. This is a Windows protection.
- All monitors together use GDI capture and are heavier.
- Zoom needs time after Stop: roughly a quarter to a half of the zoomed duration on a 4th-gen i5 (estimate).
- With a video size below the screen size, zoomed parts are enlarged from the smaller video.
- The app is unsigned until SignPath is set up (docs/CODE-SIGNING.md).

## Stages

1. **Stage 1 (done):** monitor / all monitors / area / window,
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
   with optional follow re-centering. Smooth zoom: v0.6.0.)
3. **Stage 3 (capture part done in v0.6.0):** Windows Graphics Capture / Desktop Duplication engine,
   zero-copy path to hardware encoders, H.265/AV1 where supported,
   long-recording stability (disk-space guard, segment auto-split option).
4. **Stage 4:** polished UI, Inno Setup installer (script included),
   SignPath free signing, auto-update check (opt-in, no tracking).
5. **Stage 5 (done in v0.6.0):** basic editor on the same FFmpeg core — trim/cut (stream copy
   where possible), merge, extract audio, resize/re-encode export.

## Performance defaults

- Balanced 1080p30 ≈ 5 Mbps → about 37 MB per 10 minutes.
- Small-file 720p30 ≈ 1.2 Mbps → about 9 MB per 10 minutes.
- Bitrate is computed from width × height × fps × quality factor, capped
  0.4–40 Mbps, so low-end and high-end PCs both get sane settings.
- Hardware encoder first means recording should cost only a few percent CPU
  on Quick Sync / NVENC machines.
