# Build PhotoMerge for Windows: a folder with PhotoMerge.exe and everything it needs,
# zipped. Run on Windows (PowerShell 7) or anywhere with the .NET 11 SDK:
#
#     ./build.ps1 [-Version 1.0.3] [-Runtime win-x64] [-NoTools]
#
# -NoTools skips downloading ExifTool and FFmpeg (the app then needs them on PATH:
# without ExifTool it cannot save a clean library; without FFmpeg videos match only
# when their files are identical).
param(
    [string]$Version = "1.0.3",
    [string]$Runtime = "win-x64",
    [switch]$NoTools
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"

$out = Join-Path $PSScriptRoot "dist/PhotoMerge"
if (Test-Path dist) { Remove-Item dist -Recurse -Force }

dotnet publish src/PhotoMerge.App -c Release -r $Runtime --self-contained true `
    -p:Version=$Version -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false `
    -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

Get-ChildItem $out -Filter *.pdb | Remove-Item -Force   # debug symbols of the drawing libraries, 100 MB nobody needs

Copy-Item ../LICENSE $out/LICENSE.txt -ErrorAction SilentlyContinue
Copy-Item THIRD-PARTY.md $out/
# plain text, opens in Notepad: what to do when SmartScreen asks, and the three steps
Copy-Item READ_ME_FIRST.txt "$out/Read me first.txt"

if (-not $NoTools) {
    $tmp = Join-Path $PSScriptRoot "dist/tmp"
    New-Item -ItemType Directory -Force $tmp | Out-Null

    # ExifTool (Phil Harvey): writes the dates and places into the saved copies.
    $ver = (Invoke-WebRequest "https://exiftool.org/ver.txt" -UseBasicParsing).Content.Trim()
    Write-Host "ExifTool $ver"
    # The Windows zip is hosted on SourceForge (exiftool.org links there). A plain user
    # agent gets the file itself; a browser's gets a download page.
    Invoke-WebRequest "https://sourceforge.net/projects/exiftool/files/exiftool-${ver}_64.zip/download" `
        -OutFile "$tmp/exiftool.zip" -UseBasicParsing -UserAgent "curl/8"
    Expand-Archive "$tmp/exiftool.zip" "$tmp/exiftool" -Force
    $src = Get-ChildItem "$tmp/exiftool" -Directory | Select-Object -First 1
    New-Item -ItemType Directory -Force "$out/exiftool" | Out-Null
    Copy-Item "$($src.FullName)/exiftool_files" "$out/exiftool/exiftool_files" -Recurse
    Copy-Item -LiteralPath "$($src.FullName)/exiftool(-k).exe" "$out/exiftool/exiftool.exe"

    # FFmpeg (LGPL build): reads frames from videos so re-encoded copies can be matched.
    Invoke-WebRequest "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-lgpl.zip" `
        -OutFile "$tmp/ffmpeg.zip" -UseBasicParsing
    Expand-Archive "$tmp/ffmpeg.zip" "$tmp/ffmpeg" -Force
    $ff = Get-ChildItem "$tmp/ffmpeg" -Directory | Select-Object -First 1
    New-Item -ItemType Directory -Force "$out/ffmpeg" | Out-Null
    Copy-Item "$($ff.FullName)/bin/ffmpeg.exe" "$out/ffmpeg/"
    Copy-Item "$($ff.FullName)/LICENSE.txt" "$out/ffmpeg/LICENSE.txt"

    Remove-Item $tmp -Recurse -Force
}

$zip = Join-Path $PSScriptRoot "dist/PhotoMerge-$Version-$Runtime.zip"
Compress-Archive -Path $out -DestinationPath $zip -Force
Write-Host "built $zip"
# a checksum for the release notes
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
"$hash  $(Split-Path $zip -Leaf)" | Set-Content -NoNewline -Encoding ascii "$zip.sha256"
Write-Host "sha256 $hash"
