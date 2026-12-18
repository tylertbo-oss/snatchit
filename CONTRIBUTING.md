# Contributing to SnatchIt

Thanks for helping! Bug reports, ideas and pull requests are all welcome.

## Reporting a bug

Open an issue with the **Something's not working** form. In SnatchIt, **Settings › About › Copy problem report**
gives everything needed to track it down (Windows version, screens, graphics card, recent log lines) with file names,
folders and your account name already taken out.

## Building it

You need Windows 11, the .NET 10 SDK, and for the installer Inno Setup and FFmpeg:

```powershell
winget install Microsoft.DotNet.SDK.10
dotnet test tests/SnatchIt.Core.Tests          # 90+ unit tests, about a minute
dotnet run --project src/SnatchIt.App          # run SnatchIt from source
```

The full installer: see "Build the installer" in the [README](README.md).

## Layout

| Folder | What's there |
|---|---|
| `src/SnatchIt.Core` | Everything that isn't UI: settings, library (SQLite), image operations, effects, annotations, exporters. Fully unit-tested. |
| `src/SnatchIt.App` | The WPF app: capture, recording, editor, settings, tray. UI is built in C#; styles are in `Themes/SnatchIt.xaml`. |
| `tests/SnatchIt.Core.Tests` | xUnit tests for Core. |
| `installer` | Inno Setup script, artwork and third-party licenses. |
| `build/build.ps1` | Builds and packages the installer. |

## Pull requests

- Keep each pull request to one change, and add a test in `SnatchIt.Core.Tests` when the change is in Core.
- Match the look: use the `SD.*` styles and brushes rather than new colors, and check light and dark mode.
- Write interface text plainly: say what happens, in US English, without jargon.
- SnatchIt stays offline and private: no telemetry, accounts or new network calls without discussing it first.
- CI builds and tests every pull request on Windows.

By contributing, you agree that your contribution is licensed under the project's [MIT License](LICENSE).

## Releasing (maintainers)

Publish a GitHub release with a tag like `v2.6.0`. The Release workflow builds the installer, attaches it with
its checksum and FFmpeg's source, and everyone's SnatchIt offers the update within a day.
