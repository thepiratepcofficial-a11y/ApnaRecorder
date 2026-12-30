# Third-party components

ApnaRecorder itself is MIT licensed (see `LICENSE`). It uses these free and
open-source components, each under its own licence:

| Component | Used for | Licence |
|---|---|---|
| [FFmpeg](https://ffmpeg.org) 9.1, built by `scripts/build-ffmpeg-min.sh` with the patches in `scripts/ffmpeg-patches` | Screen capture, H.264 encoding, audio mixing, zoom, editing, MP4 writing | LGPL-2.1-or-later. Shipped as a separate program in the `ffmpeg` folder, never linked into ApnaRecorder. Licence text: `ffmpeg/FFMPEG-LICENSE.txt`; source and exact versions: `ffmpeg/FFMPEG-SOURCE.txt`. |
| [Intel libvpl](https://github.com/intel/libvpl) (inside the FFmpeg build) | Finds the Intel Quick Sync driver | MIT |
| nv-codec-headers, AMD AMF headers (inside the FFmpeg build) | Interfaces to NVIDIA and AMD encoders | MIT |
| [NAudio](https://github.com/naudio/NAudio) 2.2.1 | WASAPI microphone and system-audio (loopback) capture | MIT |
| [.NET 10](https://github.com/dotnet/runtime) | Application runtime (bundled in the self-contained build) | MIT |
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
