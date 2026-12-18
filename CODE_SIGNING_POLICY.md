# Code signing policy

**Status:** SnatchIt is applying to the [SignPath Foundation](https://signpath.org) open-source program.
Until it is accepted, installers are unsigned and Windows shows a SmartScreen warning.

Once accepted, Windows release installers will carry this notice:

> Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## What gets signed

Only `SnatchIt-Setup-<version>.exe` and the SnatchIt program files inside it, built from this repository's
source by the [Release workflow](.github/workflows/release.yml) on GitHub Actions. Nothing built on a personal
computer is signed.

Third-party components bundled in the installer (the .NET runtime, FFmpeg, SQLite and the other libraries listed
in [the licenses folder](installer/licenses)) are not SnatchIt's code. They are shipped as their
maintainers publish them and are not re-signed with the SnatchIt certificate.

## Team roles

| Role | Members |
|---|---|
| Committers and reviewers | [tylertbo-oss](https://github.com/tylertbo-oss) |
| Approvers | [tylertbo-oss](https://github.com/tylertbo-oss) |

- **Committers** may push to `main`. Changes from anyone else arrive as pull requests and are reviewed by a reviewer before merging.
- **Approvers** approve each signing request by hand in SignPath, once per release.
- Everyone in these roles uses multi-factor authentication on GitHub and SignPath.

## Privacy

See [PRIVACY.md](PRIVACY.md). SnatchIt sends no data anywhere except a once-a-day update check on GitHub,
which can be turned off in Settings › About.
