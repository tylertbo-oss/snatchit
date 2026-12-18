<#
.SYNOPSIS
    Builds SnatchIt and its Windows installer.

.DESCRIPTION
    1. Runs the unit tests (skip with -SkipTests).
    2. Publishes SnatchIt as a self-contained, ReadyToRun win-x64 app to artifacts\publish.
    3. Collects ffmpeg.exe and ffprobe.exe into artifacts\ffmpeg (see -FfmpegDir / -DownloadFfmpeg).
    4. Compiles installer\SnatchIt.iss with Inno Setup into artifacts\installer.

    Needs the .NET 10 SDK and Inno Setup 6.3+ (winget install JRSoftware.InnoSetup).

.PARAMETER Version
    Version stamped on the app and the installer.

.PARAMETER FfmpegDir
    Folder that holds ffmpeg.exe and ffprobe.exe to bundle. If omitted, the script uses
    artifacts\ffmpeg if it is already filled, then the ffmpeg on your PATH (for example
    from "winget install Gyan.FFmpeg").

.PARAMETER DownloadFfmpeg
    Download the gyan.dev "release essentials" build instead and check it against the
    SHA-256 that gyan.dev publishes for it.

.EXAMPLE
    .\build\build.ps1
.EXAMPLE
    .\build\build.ps1 -Version 2.0.1 -FfmpegDir C:\Tools\ffmpeg\bin
#>
[CmdletBinding()]
param(
    [string]$Version = "2.0.0",
    [string]$FfmpegDir,
    [switch]$DownloadFfmpeg,
    [switch]$SkipTests,
    [switch]$SkipInstaller,
    [string]$Iscc
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root "artifacts"
$publish = Join-Path $artifacts "publish"
$ffOut = Join-Path $artifacts "ffmpeg"

function Step($text) { Write-Host ""; Write-Host "==> $text" -ForegroundColor Cyan }
function Fail($text) { Write-Host ""; Write-Host "ERROR: $text" -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- .NET SDK
Step "Checking the .NET SDK"
$sdks = & dotnet --list-sdks 2>$null
if (-not ($sdks | Where-Object { $_ -match '^10\.' })) {
    Fail "The .NET 10 SDK wasn't found. Install it with: winget install Microsoft.DotNet.SDK.10"
}
Write-Host ($sdks | Where-Object { $_ -match '^10\.' } | Select-Object -Last 1)

# ---------------------------------------------------------------- tests
if (-not $SkipTests) {
    Step "Running unit tests"
    & dotnet test (Join-Path $root "tests\SnatchIt.Core.Tests") -c Release --nologo
    if ($LASTEXITCODE -ne 0) { Fail "Unit tests failed." }
}

# ---------------------------------------------------------------- publish
Step "Publishing SnatchIt $Version"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
& dotnet publish (Join-Path $root "src\SnatchIt.App\SnatchIt.App.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:Version=$Version -p:DebugType=none `
    -o $publish --nologo
if ($LASTEXITCODE -ne 0) { Fail "dotnet publish failed." }
if (-not (Test-Path (Join-Path $publish "SnatchIt.exe"))) { Fail "SnatchIt.exe is missing from $publish." }

# ---------------------------------------------------------------- FFmpeg
Step "Collecting FFmpeg"
New-Item -ItemType Directory -Force $ffOut | Out-Null

function Resolve-RealPath($path) {
    # winget puts symlinks in %LOCALAPPDATA%\Microsoft\WinGet\Links; bundle the real files.
    $item = Get-Item $path
    if ($item.LinkType -and $item.Target) {
        $target = @($item.Target)[0]
        if (-not [IO.Path]::IsPathRooted($target)) { $target = Join-Path $item.DirectoryName $target }
        return (Get-Item $target).FullName
    }
    return $item.FullName
}

$source = $null
if ($FfmpegDir) {
    $source = $FfmpegDir
}
elseif ($DownloadFfmpeg) {
    $zipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("snatchit-ffmpeg-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory $tmp | Out-Null
    $zip = Join-Path $tmp "ffmpeg.zip"
    Write-Host "Downloading $zipUrl"
    Invoke-WebRequest $zipUrl -OutFile $zip -UseBasicParsing
    $expected = ((Invoke-WebRequest "$zipUrl.sha256" -UseBasicParsing).Content.Trim() -split '\s+')[0].ToLowerInvariant()
    $actual = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($expected -ne $actual) { Fail "The FFmpeg download didn't match its published SHA-256 ($actual vs $expected)." }
    Expand-Archive $zip -DestinationPath $tmp
    $bin = Get-ChildItem $tmp -Recurse -Filter ffmpeg.exe | Select-Object -First 1
    $source = $bin.DirectoryName
    $license = Get-ChildItem $tmp -Recurse -Filter LICENSE | Select-Object -First 1
    if ($license) { Copy-Item $license.FullName (Join-Path $ffOut "LICENSE") -Force }
}
elseif (Test-Path (Join-Path $ffOut "ffmpeg.exe")) {
    $source = $null   # already collected
}
else {
    $cmd = Get-Command ffmpeg.exe -ErrorAction SilentlyContinue
    if (-not $cmd) {
        Fail "FFmpeg wasn't found. Install it (winget install Gyan.FFmpeg), pass -FfmpegDir <folder>, or use -DownloadFfmpeg."
    }
    $source = Split-Path -Parent (Resolve-RealPath $cmd.Source)
}

if ($source) {
    foreach ($exe in "ffmpeg.exe", "ffprobe.exe") {
        $p = Join-Path $source $exe
        if (-not (Test-Path $p)) { Fail "$exe wasn't found in $source." }
        Copy-Item (Resolve-RealPath $p) (Join-Path $ffOut $exe) -Force
    }
    # "Shared" builds keep most of FFmpeg in DLLs next to the programs.
    Get-ChildItem $source -Filter *.dll | Copy-Item -Destination $ffOut -Force
    # Builds usually keep their license one level up from bin.
    foreach ($candidate in (Join-Path $source "LICENSE"), (Join-Path (Split-Path -Parent $source) "LICENSE")) {
        if ((Test-Path $candidate) -and -not (Test-Path (Join-Path $ffOut "LICENSE"))) { Copy-Item $candidate (Join-Path $ffOut "LICENSE") }
    }
}

# Record exactly which FFmpeg is bundled; the license notes point to this file.
(& (Join-Path $ffOut "ffmpeg.exe") -hide_banner -version | Select-Object -First 3) | Out-File -Encoding utf8 (Join-Path $ffOut "BUILD.txt")

$encoders = & (Join-Path $ffOut "ffmpeg.exe") -hide_banner -encoders 2>$null | Out-String
foreach ($enc in "h264_nvenc", "hevc_nvenc", "av1_nvenc", "libx264", "libvpx-vp9", "libopus", "aac") {
    if ($encoders -match "\b$([regex]::Escape($enc))\b") { Write-Host "  found encoder $enc" }
    else { Write-Host "  missing encoder $enc (exports that need it will fall back or be unavailable)" -ForegroundColor Yellow }
}
& (Join-Path $ffOut "ffmpeg.exe") -hide_banner -version | Select-Object -First 1

# ---------------------------------------------------------------- installer
if ($SkipInstaller) { Step "Done (installer skipped). App is in $publish"; exit 0 }

Step "Building the installer"
if (-not $Iscc) {
    $candidates = @(
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path $_) }
    $Iscc = $candidates | Select-Object -First 1
}
if (-not $Iscc) { Fail "Inno Setup wasn't found. Install it with: winget install JRSoftware.InnoSetup" }

& $Iscc "/DAppVersion=$Version" "/DPublishDir=$publish" "/DFfmpegDir=$ffOut" (Join-Path $root "installer\SnatchIt.iss")
if ($LASTEXITCODE -ne 0) { Fail "Inno Setup failed." }

$setup = Join-Path $artifacts "installer\SnatchIt-Setup-$Version.exe"
Step "Done"
Write-Host "Installer: $setup"
Write-Host ("Size: {0:N1} MB" -f ((Get-Item $setup).Length / 1MB))
