# Privacy

SnatchIt runs entirely on your PC. It has no accounts, no analytics and no telemetry.

## What stays on your PC

Your captures, recordings, the library, its search index and your settings are stored only on your computer,
in the storage folder you choose (by default `Pictures\SnatchIt`) and in `%LOCALAPPDATA%\SnatchIt`.
Text recognition ("Read text in captures", Grab text) uses Windows' built-in OCR engine, which runs locally.
Nothing is uploaded anywhere.

## The one network request

Once a day SnatchIt asks GitHub for the latest release of this project
(`https://api.github.com/repos/tylertbo-oss/snatchit/releases/latest`) to tell you when an update is available.
The request carries no information about you or your captures, only what any web request carries
(your IP address and a user agent). GitHub's handling of that request is covered by the
[GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

If you choose **Get update**, SnatchIt downloads the installer from this project's GitHub releases.

To turn the check off, go to **Settings › About** and switch off **Check for updates automatically**.

## Sharing

SnatchIt only sends a capture somewhere when you do it yourself, for example by copying it to the clipboard
or saving it to a folder.

## Questions

Open an [issue](https://github.com/tylertbo-oss/snatchit/issues) if anything here is unclear.
