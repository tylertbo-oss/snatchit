# SnatchIt

[![CI](https://github.com/tylertbo-oss/snatchit/actions/workflows/ci.yml/badge.svg)](https://github.com/tylertbo-oss/snatchit/actions/workflows/ci.yml) [![Latest release](https://img.shields.io/github/v/release/tylertbo-oss/snatchit)](https://github.com/tylertbo-oss/snatchit/releases/latest) [![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

A free, open-source screen capture app for Windows 11, in the spirit of Snagit: screenshots, scrolling captures,
screen recording, GIFs, text grab and a full markup editor. No accounts, no subscription, no telemetry.

![The SnatchIt editor with arrows, numbered steps, a callout and blurred emails](docs/images/editor.png)

<p align="center">
  <img src="docs/images/capture.png" width="49%" alt="The capture window: All-in-one, Image and Video, one Capture button">
  <img src="docs/images/settings.png" width="49%" alt="Settings">
</p>

## Download

1. Go to **[Releases](https://github.com/tylertbo-oss/snatchit/releases/latest)** and download `SnatchIt-Setup-x.y.z.exe`.
2. Run it. If Windows shows **"Windows protected your PC"**, click **More info**, then **Run anyway**
   (the installer isn't code-signed yet; see the [code signing policy](CODE_SIGNING_POLICY.md)).
3. Press **Print Screen** to capture. The welcome screen walks you through the rest.

SnatchIt checks GitHub once a day for a newer version (you can turn that off in Settings › About).
**Settings › About › Get update** installs the newest one. Uninstalling leaves your captures alone.

Needs Windows 11 (64-bit).

Built with C# on .NET 10 and WPF (Fluent theme). It uses Windows Graphics Capture, Media Foundation
with NVIDIA NVENC, WASAPI, FFmpeg, the Windows OCR engine and SQLite.

SnatchIt was called SnapDesk before version 2. The installer replaces SnapDesk, and the first start copies its settings,
library and templates. Old captures stay in `Pictures\SnapDesk` and stay in the library.

## What it does

| Area | Features |
|---|---|
| Capture window | One big button; All-in-one, Image and Video tabs; saved presets, each with its own shortcut |
| All-in-one | Print Screen, click a window or drag an area, then choose image, video, scrolling or text |
| Screenshots | Region (frozen screen, pixel magnifier, window snapping), window, full screen, one monitor, scrolling, delayed; multi-monitor and per-monitor DPI; auto copy to clipboard; repeat last region; OCR straight to the clipboard |
| Editor | One window with labelled tools, quick styles (plus your own favorites) and a tray of recent captures; saves by itself and keeps the original when you crop. Arrows, callouts, shapes, text, highlighter, pen, numbered step markers, blur and pixelate, spotlight, effects (torn and wavy edges, shadows, rounded corners), magnifier, stamps, cut out a strip, crop, resize, rotate, flip, OCR, combine images, full undo and redo, editable `.snatchit` projects |
| Sharing | Copy, drag into any app, save as, email with Outlook (the image goes in the message body), send to a new PowerPoint slide, print (Ctrl+P) |
| Recording | Region, window (follows the window) or whole display; microphone and system audio as separate tracks with live mute; pause and resume; cursor highlight and click rings; NVENC H.264 with automatic software fallback |
| Video editor | Right in the main editor: frame-accurate trim, export to MP4 (H.264, HEVC, AV1), WebM (VP9) and GIF, resize, frame rate, speed, keep both audio tracks |
| GIF creator | Trim, frame rate, size, colours, dithering, loop; live size estimate; Discord, Teams and Documentation presets with "Make it fit" |
| Instructions | Records a step for each click, with the clicked control's name and a click marker; reorder, edit, notes, annotate; templates for IT SOPs; export to PDF, Word, HTML and Markdown |
| Library | Every capture in one place; search by text inside images (OCR), file name, tags, type and date; favourites, collections, any storage folder, cleanup rules |

## Using it at work

Each release includes an MSI (`SnatchIt-<version>.msi`) that drops straight into Intune as a line-of-business app.
SnatchIt installs silently for all users and can be managed with Intune or Group Policy (turn off the update
check, force start at sign-in, set the capture folder). Each release includes the ADMX templates
(`SnatchIt-PolicyTemplates.zip`). Step-by-step: [docs/DEPLOYING.md](docs/DEPLOYING.md).

## Privacy and code signing

SnatchIt keeps everything on your PC. Its only network request is the daily update check on GitHub, which you
can turn off. Details: [PRIVACY.md](PRIVACY.md). How releases are built and signed:
[CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Default shortcuts

| Shortcut | Action |
|---|---|
| Print Screen | All-in-one capture |
| Ctrl+Shift+Print Screen | Capture an area |
| Ctrl+Print Screen | Capture a window |
| Shift+Print Screen | Capture the full screen |
| Ctrl+Alt+M | Capture the monitor under the pointer |
| Ctrl+Alt+S | Scrolling capture |
| Ctrl+Alt+D | Delayed capture |
| Ctrl+Alt+L | Repeat the last area |
| Ctrl+Alt+T | Grab text (OCR) |
| Ctrl+Alt+R / P / X | Record, pause or resume, stop |
| Ctrl+Alt+I | Start or finish recording instruction steps |
| Ctrl+Alt+A | Add an instruction step now |
| Ctrl+Alt+B | Show the capture window |
| Ctrl+Alt+O | Open the library |

All of them can be changed in Settings > Shortcuts. To use Print Screen, turn off "Use the Print screen
key to open screen capture" in Windows Settings > Accessibility > Keyboard. SnatchIt offers a button
that opens that page.

## Build the installer

On Windows 11:

```powershell
winget install Microsoft.DotNet.SDK.10
winget install JRSoftware.InnoSetup
winget install Gyan.FFmpeg
powershell -ExecutionPolicy Bypass -File .\build\build.ps1
```

The installer is written to `artifacts\installer\SnatchIt-Setup-<version>.exe`. Options:
`-Version 2.1.1`, `-FfmpegDir <folder>`, `-DownloadFfmpeg`, `-SkipTests`, `-SkipInstaller`.

The installer:
- installs per user with no admin prompt, or for all users if you choose;
- bundles a self-contained .NET runtime and FFmpeg;
- adds Start menu entries and the `.snatchit` and `.sdsteps` file types;
- closes a running SnatchIt before upgrading.

The uninstaller removes the app and its startup entry. It asks before removing settings, and never
deletes your captures.

## Where things are kept

| What | Where |
|---|---|
| Captures, recordings, GIFs, instruction files | `Pictures\SnatchIt` (changeable in Settings > General > Saving) |
| Settings, library database, templates | `%APPDATA%\SnatchIt` |
| Thumbnails, temp files, log | `%LOCALAPPDATA%\SnatchIt` |

## Repository layout

```
src/SnatchIt.Core        Platform-neutral logic: settings, library (SQLite), annotations, image codecs,
                         FFmpeg command building, GIF planning, instruction model and exporters
src/SnatchIt.App         The WPF app: capture, recording, editor, video and GIF tools,
                         instruction builder, library, settings, tray
tests/SnatchIt.Core.Tests  xUnit tests (run real FFmpeg when it's installed)
installer/               Inno Setup script and third-party notices
build/build.ps1          Test, publish and package
docs/                    Implementation plan and the Windows test plan
```

## Testing

`dotnet test tests/SnatchIt.Core.Tests` runs the core tests on any OS. The Windows-only behaviour
(capture, DPI, recording, audio sync, NVENC, installer) is covered by the checklist in
[docs/WINDOWS_TEST_PLAN.md](docs/WINDOWS_TEST_PLAN.md).

## Releasing a new version

Publish a release on GitHub (Releases › Draft a new release) with a new tag like `v2.6.0`. The `Release` workflow builds the installer on a clean
Windows machine, runs the tests and attaches `SnatchIt-Setup-2.6.0.exe`, its checksum and FFmpeg's exact source to the release.
Everyone's SnatchIt notices it within a day.

## Contributing

Bug reports, ideas and pull requests are welcome; see [CONTRIBUTING.md](CONTRIBUTING.md). Please report security
problems privately ([SECURITY.md](SECURITY.md)) and follow the [code of conduct](CODE_OF_CONDUCT.md).

## License

SnatchIt is released under the [MIT License](LICENSE). It bundles FFmpeg (GPL v3) as a separate program and other
open-source libraries; see [installer/licenses](installer/licenses/READ-ME.txt).

