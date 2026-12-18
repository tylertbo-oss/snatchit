# SnatchIt — Implementation Plan

SnatchIt is a native Windows 11 screen capture, recording and documentation tool. It runs offline: no accounts and no telemetry. Its only network call is an optional once-a-day update check against GitHub Releases.

## 1. Platform decision: WPF on .NET 10 (not WinUI 3)

| | WPF (.NET 10) | WinUI 3 (Windows App SDK) |
|---|---|---|
| Windows 11 look | Built-in Fluent theme (`ThemeMode`), Mica backdrop via DWM, light/dark follows system | Native Fluent |
| Overlay windows (region picker spanning all monitors, click-through cursor effects, floating toolbar) | Mature: per-pixel transparency, `WS_EX_TRANSPARENT`, topmost, layered | Weak: no transparent windows without heavy Win32 workarounds |
| Unpackaged deployment + classic installer | Trivial | Requires Windows App SDK runtime bootstrapper |
| Build in CI / off-Windows | Builds with `EnableWindowsTargeting` | XAML compiler only runs on Windows |
| WinRT APIs (Graphics Capture, OCR, Media Foundation transcoder) | Available through the Windows SDK projection TFM | Available |

WPF wins on the things a capture tool depends on most: transparent overlays across monitors and a simple installer. The Windows SDK target framework (`net10.0-windows10.0.22621.0`) gives WPF full access to Windows Graphics Capture, `Windows.Media.Ocr` and `Windows.Media.Transcoding`.

## 2. Architecture

```
SnatchIt.sln
├─ src/SnatchIt.Core        (net10.0, platform-neutral, fully unit-tested)
│   ├─ Settings             JSON settings, hotkey model, defaults
│   ├─ Library              SQLite (FTS5) capture history, search query parser, tags, collections, favorites, cleanup policies
│   ├─ Imaging              BGRA pixel buffers, pixelate, blur, crop, rotate, resize, combine, scroll-stitch, PNG writer/reader
│   ├─ Annotations          Annotation document model (arrows, shapes, text, highlight, step markers, redaction), serialization, undo/redo
│   ├─ Media                FFmpeg command builder (MP4/WebM/GIF, trim, concat, mux), GIF size estimator, platform presets
│   └─ Docs                 Instruction (tutorial) model, SOP templates, exporters: PDF, Word (.docx), HTML, Markdown
├─ src/SnatchIt.App         (net10.0-windows, WPF)
│   ├─ Interop              Win32 (monitors, DPI, windows, hooks, hotkeys, tray), D3D11 (Vortice), Windows Graphics Capture
│   ├─ Capture              Region overlay with magnifier, window picker, fullscreen, delayed, scrolling capture, clipboard
│   ├─ Recording            WGC → Media Foundation hardware encoder (NVENC on RTX), WASAPI mic + system audio, pause/resume, cursor + click effects
│   ├─ Editor               Annotation canvas, tools, properties, crop/resize/rotate, OCR, undo/redo, combine
│   ├─ Video                Trim, export (MP4/WebM/GIF), GIF creator with size preview
│   ├─ Instructions         Workflow recorder (auto-capture on click), step editor, templates, export
│   ├─ Library              Grid browser, search, tags, favorites, collections
│   └─ Shell                Tray icon, floating capture toolbar, settings window, global hotkeys, single instance
├─ tests/SnatchIt.Core.Tests (xUnit)
└─ installer/               Inno Setup script + build.ps1 (publish, bundle FFmpeg, build installer)
```

Third-party components (all permissive, all offline):
- Microsoft.Data.Sqlite (MIT) — capture history with FTS5 full-text search
- Vortice.Direct3D11 / DXGI (MIT) — D3D11 device and texture work for Windows Graphics Capture
- NAudio 2.2.1 (MIT) — WASAPI microphone and loopback (system audio) capture
- PDFsharp-MigraDoc 6 (MIT) — PDF export
- DocumentFormat.OpenXml (MIT) — Word export
- FFmpeg (LGPL/GPL build, shipped next to the app as `ffmpeg.exe`) — WebM/GIF encoding, trimming, conversion

## 3. Key technical approaches

**Screenshots.** Region and fullscreen captures freeze the whole virtual desktop with one GDI BitBlt (including layered windows), then show a per-monitor overlay for selection, so menus and tooltips can be captured. Window captures use Windows Graphics Capture (correct for occluded windows and Win11 rounded corners), with `PrintWindow(PW_RENDERFULLCONTENT)` as a fallback. The process is Per-Monitor-V2 DPI aware so coordinates are physical pixels on every monitor regardless of scale.

**Magnifier.** The overlay shows a zoomed pixel grid, the cursor's physical coordinates, selection size and the pixel colour; arrow keys nudge by one pixel.

**Scrolling capture.** SnatchIt captures the region, sends wheel input to the window under it, captures again, and stitches frames by finding the largest row-hash overlap. It stops when the content stops changing or the user presses Esc.

**Video.** Windows Graphics Capture delivers GPU frames (monitor or window). Frames are cropped on the GPU, then handed to `MediaStreamSource` → `MediaTranscoder` with hardware acceleration on, which uses the NVIDIA NVENC Media Foundation encoder on an RTX card (software fallback otherwise). Microphone and system audio are captured with WASAPI, resampled to 48 kHz stereo, mixed per the user's toggles, and timestamped from the same QueryPerformanceCounter clock as the video, which keeps them in sync. Pause stops sample delivery and shifts later timestamps, so the result has no gap. MP4 is written directly; WebM, GIF, trimming and re-export go through FFmpeg (NVENC used for H.264/HEVC re-encodes when available).

**Cursor effects.** A click-through, topmost overlay draws a highlight ring around the cursor and ripple rings on clicks; it is on screen, so the capture includes it. SnatchIt's own toolbar and recording border are excluded from capture with `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`.

**OCR.** `Windows.Media.Ocr` (built into Windows, offline). Text is stored in the SQLite FTS5 index for library search.

**Instruction builder.** A low-level mouse hook captures the screen on each click (marked with the click point), and UI Automation reads the clicked element's name and the window title to draft a description ("Click **Save** in Notepad"). Steps can be reordered, edited and annotated, then exported to PDF, Word, HTML or Markdown using an SOP template (title page, purpose, scope, prerequisites, steps, revision history).

## 4. Phases

| Phase | Scope | Verified here (Linux) | Verified on a real PC |
|---|---|---|---|
| 1. Foundation | Solution, Core library: settings, SQLite library + search + cleanup, imaging primitives, annotation model + undo/redo | Unit tests | — |
| 2. Capture + shell | Tray, hotkeys, floating toolbar, region/window/fullscreen/delayed/scrolling capture, magnifier, clipboard, multi-monitor/DPI, library window | Builds; stitching + geometry unit tests | Capture on mixed-DPI monitors |
| 3. Editor | Annotation tools, step markers, blur/pixelate, crop/resize/rotate, OCR, undo/redo, combine images, export | Builds; model + pixel-op tests | Interactive editing, OCR accuracy |
| 4. Video + GIF | Recorder (WGC + MF/NVENC + WASAPI), pause/resume, cursor effects, trim, MP4/WebM/GIF export, GIF creator with size estimate and presets | FFmpeg pipelines tested end-to-end with synthetic video | NVENC, audio sync, 4K/high-refresh performance |
| 5. Instruction builder | Workflow recorder, step editor, templates, PDF/Word/HTML/Markdown export | All exporters tested, output files opened and validated | Click capture across apps |
| 6. Installer + hardening | Inno Setup installer/uninstaller, FFmpeg bundling, start-with-Windows, file association, crash log, test checklist | Script lint | Install/uninstall, full checklist |

## 5. Honest testing split

This project is built in a Linux cloud container. Everything platform-neutral (database, search, imaging, stitching, annotation model, FFmpeg pipelines, all four document exporters) is unit-tested here. Everything that needs Windows (Graphics Capture, WASAPI, NVENC, DPI, overlays, hooks, the installer itself) compiles here but has to be run on Windows. `docs/WINDOWS_TEST_PLAN.md` lists every check to run, and the fastest way to close that gap is a Claude Code session on the Windows PC, which can run the app, read logs and fix issues directly.
