# Deploying SnatchIt at work (Intune, Group Policy)

SnatchIt runs entirely on the PC. With the **Turn off update checks** policy set it makes no network
connections at all, and captures are only sent anywhere when someone shares them (copy, save, email, print).

## 1. Install with Intune: the MSI (easiest)

Each release includes `SnatchIt-<version>.msi`, built for managed deployment: always all-users, always silent-friendly.

1. Download `SnatchIt-2.7.1.msi` from [Releases](https://github.com/tylertbo-oss/snatchit/releases) and check it
   against `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\SnatchIt-2.7.1.msi -Algorithm SHA256
   ```
2. In Intune: **Apps › Windows › Add › Line-of-business app**, upload the `.msi`.
3. **App install context:** Device. Leave **Ignore app version** set to *No* so later versions upgrade it.
4. Assign it. That's all: Intune reads the product code for detection and installs it silently.

What the MSI does:

- Installs to `C:\Program Files\SnatchIt` with Start menu shortcuts, the `.snatchit` and `.sdsteps` file types and
  "Open with" for images.
- Starts SnatchIt in everyone's tray at sign-in. Anyone who turns off **Start SnatchIt when I sign in** stays off,
  unless you force it with the policy below.
- **Leaves updating to you:** a copy installed from the MSI never checks GitHub and has no Get update button,
  so it can't install a second copy next to the managed one. To update, upload the new MSI as a new app with
  supersedence (or replace the file); it upgrades in place and keeps everyone's settings and library.
- Closes a running SnatchIt before it replaces files, so no restart is needed.
- Won't install over a copy put there with `SnatchIt-Setup.exe /ALLUSERS`: uninstall that one first.

Silent install and uninstall by hand, or for SCCM or a script:

```powershell
msiexec /i SnatchIt-2.7.1.msi /qn /norestart /l*v "$env:TEMP\SnatchIt-install.log"
msiexec /x SnatchIt-2.7.1.msi /qn /norestart
```

## 1b. Install with Intune: the setup .exe (Win32 app)

Use this if you'd rather have the same installer as everyone else, including its in-app updates.

1. Download `SnatchIt-Setup-<version>.exe` from [Releases](https://github.com/tylertbo-oss/snatchit/releases)
   and check it against `SHA256SUMS.txt` from the same release:
   ```powershell
   Get-FileHash .\SnatchIt-Setup-2.6.0.exe -Algorithm SHA256
   ```
2. Wrap it with the [Microsoft Win32 Content Prep Tool](https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool):
   ```powershell
   IntuneWinAppUtil.exe -c .\source -s SnatchIt-Setup-2.6.0.exe -o .\output
   ```
3. In Intune: **Apps › Windows › Add › Windows app (Win32)**, upload the `.intunewin`, and use:

| Field | Value |
|---|---|
| Install command | `SnatchIt-Setup-2.6.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ALLUSERS /CLOSEAPPLICATIONS /SP-` |
| Uninstall command | `"%ProgramFiles%\SnatchIt\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART` |
| Install behavior | System |
| Device restart behavior | No specific action |
| Return codes | 0 success. 7 = SnatchIt was running and couldn't be closed: Intune retries later (set it to Retry) |
| Operating system | 64-bit, Windows 11 21H2 (22000) or later |

**Detection rule**, either of these:

- **File:** `%ProgramFiles%\SnatchIt`, file `SnatchIt.exe`, *String (version)*, *Greater than or equal to* `2.6.0`
- **Registry:** `HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{B2D4E8A1-70C6-4F39-A5D7-1E93C64F0B28}_is1`,
  value `DisplayVersion`, *Version comparison*, *Greater than or equal to* `2.6.0`

What an all-users install does:

- Installs to `C:\Program Files\SnatchIt`, so standard users can't change or remove it.
- Adds a sign-in entry (`HKLM\...\Run\SnatchIt`) so SnatchIt is in everyone's tray after they sign in.
  Anyone who turns off **Start SnatchIt when I sign in** stays off, unless you force it with the policy below.
- Doesn't start SnatchIt as SYSTEM after the install. It starts at the next sign-in.
- Doesn't take over the Print Screen key on its own. SnatchIt asks each user once, on first start.

**Updating:** deploy the new version as a new Win32 app with supersedence, or update the content and the
detection version. The installer closes running copies (`/CLOSEAPPLICATIONS`) and keeps each user's settings and library.

**Per-user install** (no admin rights, for a single person): run the installer normally, or with
`/VERYSILENT /CURRENTUSER`. It goes to `%LOCALAPPDATA%\Programs\SnatchIt`.

## 2. Settings you can manage

All policies live under `Software\Policies\SnatchIt` in `HKEY_LOCAL_MACHINE` (wins) or `HKEY_CURRENT_USER`.
SnatchIt reads them at start-up; locked settings show **Set by your organization**.

| Policy | Registry value | Effect |
|---|---|---|
| Turn off update checks | `DisableUpdates` DWORD `1` | No connection to GitHub, no Get update button, and users can't turn the check back on |
| Start SnatchIt at sign-in | `StartWithWindows` DWORD `1` or `0` | Forces start at sign-in on or off |
| Folder for captures | `StorageFolder` REG_EXPAND_SZ | e.g. `%OneDrive%\Pictures\SnatchIt`. Environment variables are expanded; relative paths are ignored |

### Intune: import the ADMX template (recommended)

1. **Devices › Configuration › Import ADMX**. Upload [`deploy/policies/SnatchIt.admx`](../deploy/policies/SnatchIt.admx)
   with [`deploy/policies/en-US/SnatchIt.adml`](../deploy/policies/en-US/SnatchIt.adml).
2. **Create › New policy › Windows 10 and later › Templates › Imported Administrative templates (Preview)**.
3. Open **SnatchIt** under Computer Configuration (or User Configuration) and set what you need.

### Intune: Settings Catalog or a script instead

If you'd rather not import an ADMX, set the values with a remediation or platform script:

```powershell
$key = 'HKLM:\SOFTWARE\Policies\SnatchIt'
New-Item -Path $key -Force | Out-Null
New-ItemProperty -Path $key -Name DisableUpdates   -PropertyType DWord -Value 1 -Force | Out-Null
New-ItemProperty -Path $key -Name StartWithWindows -PropertyType DWord -Value 1 -Force | Out-Null
# New-ItemProperty -Path $key -Name StorageFolder -PropertyType ExpandString -Value '%OneDrive%\Pictures\SnatchIt' -Force | Out-Null
```

### Group Policy (on-premises)

Copy `SnatchIt.admx` to `\\<domain>\SYSVOL\<domain>\Policies\PolicyDefinitions` and `en-US\SnatchIt.adml` to the
`en-US` folder there (or to `C:\Windows\PolicyDefinitions` on one PC). The settings appear under
**Administrative Templates › SnatchIt**.

## 3. What to tell your security team

- **Source:** public on GitHub under the MIT license. Every installer is built from that source by GitHub Actions
  ([release workflow](../.github/workflows/release.yml)); `SHA256SUMS.txt` is published with each release.
- **Network:** installed from the MSI, or with `DisableUpdates` set, none. Without it, one HTTPS request a day to `api.github.com` asking for
  the latest version number. See [PRIVACY.md](../PRIVACY.md).
- **Data:** captures, the library database and settings stay on the PC (`%USERPROFILE%\Pictures\SnatchIt` or the
  folder you set, `%APPDATA%\SnatchIt` and `%LOCALAPPDATA%\SnatchIt`). Text recognition uses Windows' built-in OCR, on the device.
- **Bundled components:** the .NET runtime (self-contained), FFmpeg (GPL build, source attached to each release),
  SQLite and the libraries listed in `installer/licenses`.
- **Code signing:** see [CODE_SIGNING_POLICY.md](../CODE_SIGNING_POLICY.md). Until releases are signed, an
  application-control policy (WDAC or AppLocker) needs a hash or path rule for `C:\Program Files\SnatchIt\`.
- **Sharing:** Email with Outlook and Send to PowerPoint use the Office apps already on the PC through their own
  automation interface. No add-in is installed and nothing goes to a third party.
