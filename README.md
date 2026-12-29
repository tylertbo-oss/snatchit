# SnatchIt

**Capture your screen, mark the detail that matters, and turn a walkthrough into a guide.**

SnatchIt is a free, open-source Snagit alternative for 64-bit Windows 11. Keep screenshots, recordings and editable projects on your PC. No account, subscription or telemetry.

**[Download for Windows](https://github.com/tylertbo-oss/snatchit/releases/latest)** · [What's new](CHANGELOG.md) · [Deploy with Intune](docs/DEPLOYING.md) · [Build from source](#build-from-source)

![SnatchIt Studio editor with a curved arrow pointing to the weekly visitor peak on a sample dashboard](docs/images/editor.png)

These screenshots show the development build. Studio and the color pickers are [unreleased](CHANGELOG.md#unreleased). Build this branch to try them before the next release.

## Install and capture

1. Open the [latest release](https://github.com/tylertbo-oss/snatchit/releases/latest). Under **Assets**, download `SnatchIt-Setup-<version>.exe` and `SHA256SUMS.txt`.
2. In PowerShell, run `Get-FileHash` on the downloaded installer and match its SHA-256 value to the line for that filename. Stop if the entry is missing or different. Installers are currently [unsigned](CODE_SIGNING_POLICY.md).
3. Run the installer. Press **Print Screen**, click a window or drag a region, then choose image, video, scrolling capture or text. If Windows opens Snipping Tool, change the Print Screen setting under **Windows Settings > Accessibility > Keyboard**.

The installer includes the runtime and FFmpeg. SnatchIt stays in the system tray after you close its windows. Click the icon to capture or right-click for more commands.

## What you can do

- **Explain a screenshot.** Add arrows, callouts and numbered steps. Blur or pixelate private details, then copy the finished image. Keep a `.snatchit` project to edit later.
- **Record a demonstration.** Capture a window, region or display with separate microphone and system audio. Trim the result and export MP4, WebM or GIF.
- **Write a guide as you work.** Record steps, edit instructions and add notes. Save a `.sdsteps` project or export PDF, Word, HTML or Markdown.
- **Find an old capture.** Search filenames, tags and text recognized inside screenshots. Group related work in collections or mark favorites.

![SnatchIt library in dark mode with 12 fictional captures](docs/images/library.png)

## Pick a color

Press **Ctrl+Alt+C** anywhere on your desktop or **I** with an image open in the editor. Choose a pixel with the pointer or arrow keys. Click or press **Enter** for HEX, hold **Shift** while confirming for RGB, or press **Esc** to cancel.

The six most recent distinct samples appear under **Recent colors**. Select an annotation and choose a swatch to reuse it. Here the editor samples the blue peak and applies it to the arrow.

![The eyedropper samples #4659D8 from a chart and the selected arrow changes from orange to blue](docs/images/demo.gif)

## How it compares

| Tool | When to choose it |
| --- | --- |
| **SnatchIt** | You want local capture, video trimming and editable step guides in one Windows app. Redaction is manual. |
| [Snagit](https://www.techsmith.com/snagit/) | You need Windows and macOS support, automatic sensitive-data detection with Smart Redact, or TechSmith's Step Capture workflow. |
| [Greenshot](https://getgreenshot.org/) | You want a free, open-source Windows screenshot tool with highlighting, obfuscation and direct export to the clipboard, printer or Office. |
| [ShareX](https://getsharex.com/) | You want free, open-source capture and recording with configurable after-capture tasks and custom upload destinations. |

The links go to each project's own feature descriptions.

## Keyboard shortcuts

| Default | Action |
| --- | --- |
| Print Screen | All-in-one capture |
| Ctrl+Shift+Print Screen | Select a region |
| Ctrl+Print Screen / Shift+Print Screen | Capture a window / all screens |
| Ctrl+Alt+M / S / D / L | Current monitor / scrolling / delayed / repeat last region |
| Ctrl+Alt+C / T | Pick a screen color / copy text from a region |
| Ctrl+Alt+R / P / X | Record / pause or resume / stop |
| Ctrl+Alt+I / A | Start or finish step recording / add a step |
| Ctrl+Alt+B / O | Show the capture panel / open the library |

Change global shortcuts in **Settings > Shortcuts**. If an existing command or preset already uses Ctrl+Alt+C, assign the picker another shortcut there.

<details>
<summary>See the capture panel and shortcut settings</summary>

![Capture panel with Pick color and capture options](docs/images/capture.png)

![Shortcut settings showing the configurable screen color picker](docs/images/settings.png)

</details>

## Privacy, updates and deployment

Captures default to `Pictures\SnatchIt`. Settings and the library index live in `%APPDATA%\SnatchIt`. Thumbnails, temporary files and logs use `%LOCALAPPDATA%\SnatchIt`.

SnatchIt checks GitHub for updates about once a day by default. **Settings > About** lets you turn off automatic checks or request an update. The development build verifies the downloaded installer against the same release's checksum before launch. [Privacy details](PRIVACY.md)

For managed PCs, see the [MSI, Intune and Group Policy instructions](docs/DEPLOYING.md). Administrators can control updates, startup and capture storage with the supplied ADMX templates.

## Build from source

Install the .NET 10 SDK on Windows 11. From the repository root, run the following commands.

```powershell
dotnet test tests/SnatchIt.Core.Tests -c Release
dotnet build src/SnatchIt.App -c Release -r win-x64
dotnet run --project src/SnatchIt.App
```

### Build the installer

With the SDK installed, add Inno Setup and FFmpeg, then run the packaging script.

```powershell
winget install JRSoftware.InnoSetup
winget install Gyan.FFmpeg
.\build\build.ps1
```

The installer appears in `artifacts\installer`. See [build options](build/build.ps1), the [Windows test plan](docs/WINDOWS_TEST_PLAN.md) and [contributing guide](CONTRIBUTING.md). Report vulnerabilities through [security reporting](SECURITY.md).

SnatchIt is [MIT licensed](LICENSE). FFmpeg runs as a separate GPLv3 program. See the [third-party notices](installer/licenses/READ-ME.txt).

