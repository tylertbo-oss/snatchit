# Working on SnatchIt

SnatchIt is a free, open-source screen capture app for Windows 11. Keep changes focused and preserve existing workflows.

## Before editing

Read README.md, CONTRIBUTING.md, docs/IMPLEMENTATION_PLAN.md and docs/WINDOWS_TEST_PLAN.md. For UI work, also read src/SnatchIt.App/Themes/SnatchIt.xaml and Shell/ThemeManager.cs, Ui.cs, Icons.cs and Motion.cs under that project. Confirm the behavior in the current code before changing it.

## Build and test

Run these commands from the repository root with the .NET 10 SDK. The WPF app runs on Windows.

```powershell
dotnet test tests/SnatchIt.Core.Tests -c Release
dotnet build src/SnatchIt.App -c Release -r win-x64
dotnet run --project src/SnatchIt.App
```

Keep platform-independent logic in src/SnatchIt.Core and add xUnit tests in tests/SnatchIt.Core.Tests. Both Release checks must pass without new warnings.

## Product and UI rules

- Keep the code-built WPF UI. Ask before adding a UI framework or NuGet package. Avoid architectural rewrites and unrelated features.
- Use shared SD.* styles and brushes, Studio dimensions, Icons and Motion. Keep the orange-red brand and write UI text in plain US English.
- Preserve settings, shortcuts, file formats, library data and Intune/ADMX policies. Respect user-defined and managed values during upgrades.
- Keep capture immediate. Add no delay between a hotkey and capture. Preserve editor single-key shortcuts, keyboard access and visible focus. Honor Windows High Contrast and animation preferences.
- Keep data local. Do not add accounts, telemetry or network calls. Keep the daily update check enabled by default and honor update policy. Only launch an update after verifying the installer against the same release's SHA256SUMS.txt.
- Log real failures locally and explain actionable problems to the user. Keep private data out of examples, screenshots and demos.

## Verification and delivery

Work on a branch and make one small commit per item. Push, tag or release only when explicitly requested.

Run the relevant sections of docs/WINDOWS_TEST_PLAN.md. For visual work, capture before and after views with fake data. Check light, dark and High Contrast at 100%, 150% and 200% scaling, including mixed-DPI monitors. Report what changed, checks run, screenshots, limitations and remaining manual test sections. Distinguish simulations from live checks. Never claim a visual check you did not perform.
