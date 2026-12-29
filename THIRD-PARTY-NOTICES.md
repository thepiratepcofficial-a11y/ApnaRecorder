# Third-party components

ApnaRecorder itself is MIT licensed (see `LICENSE`). It uses these free and
open-source components, each under its own licence:

| Component | Used for | Licence |
|---|---|---|
| [FFmpeg](https://ffmpeg.org) (BtbN LGPL shared build) | Screen capture (`gdigrab`), H.264 encoding, audio mixing, MP4 writing | LGPL-3.0-or-later. Shipped as separate programs/DLLs in the `ffmpeg` folder, never linked into ApnaRecorder. Its licence text is in `ffmpeg/FFMPEG-LICENSE.txt`; source is available from ffmpeg.org and the BtbN/FFmpeg-Builds project. |
| [NAudio](https://github.com/naudio/NAudio) 2.2.1 | WASAPI microphone and system-audio (loopback) capture | MIT |
| [.NET 8](https://github.com/dotnet/runtime) | Application runtime (bundled in the self-contained build) | MIT |
| OpenH264 (inside the FFmpeg build) | Software H.264 encoding fallback | BSD-2-Clause (Cisco) |

Notes:

- The bundled FFmpeg is the **LGPL** build on purpose. GPL-only encoders
  (libx264/libx265) are not included; hardware encoders (NVENC, Quick Sync,
  AMF, Media Foundation) and OpenH264 cover H.264 encoding instead. If a
  user replaces the `ffmpeg` folder with their own GPL build, ApnaRecorder
  will happily use its libx264 too — that choice and its licence duties are
  then the user's.
- No advertisements, analytics, tracking, activation, or registration
  anywhere in this project.
