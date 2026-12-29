# Privacy

SnatchIt runs entirely on your PC. It has no accounts, no analytics and no telemetry.

## What stays on your PC

SnatchIt saves captures and recordings in the folder you choose (by default `Pictures\SnatchIt`).
Settings and the library index are in `%APPDATA%\SnatchIt`. Thumbnails, temporary files and logs
are in `%LOCALAPPDATA%\SnatchIt`. Text recognition uses the local Windows OCR engine.

The screen picker holds a frozen view of your desktop in memory while you choose a pixel.
Picking a color copies its HEX or RGB value to the Windows clipboard. SnatchIt saves up to six
recent color values in settings for reuse. Sampling does not add a screenshot to your library.

## Update requests

By default, SnatchIt checks GitHub for the latest release about once a day
(`https://api.github.com/repos/tylertbo-oss/snatchit/releases/latest`). GitHub receives your
IP address and a user agent that includes the SnatchIt version. SnatchIt does not send your
captures, sampled colors or library data with these requests. See the
[GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

**Get update** checks for a newer release. If an installer is available, SnatchIt retrieves
`SHA256SUMS.txt` and checks the downloaded installer against the listed SHA-256 hash before
running it. Missing or mismatched checksums prevent installation. If the release has no installer,
SnatchIt opens the release page in your browser.

Turn off **Settings > About > Check for updates automatically** to stop background checks.
You can still request updates manually unless your organization disables updates.

## Sharing

SnatchIt does not upload your captures. If you use a synced folder or clipboard, your sync
provider may copy files or clipboard contents to other devices.

## Questions

Open an [issue](https://github.com/tylertbo-oss/snatchit/issues) if anything here is unclear.
