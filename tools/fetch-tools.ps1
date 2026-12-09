<#
.SYNOPSIS
  Puts the phone tools named in tools\tools.conf into a folder (default tools\bundle): adb.exe and its DLLs,
  scrcpy.exe and its DLLs, scrcpy-server, the licences, and the companion APK.

.DESCRIPTION
  Every download is checked against the SHA-256 written in tools.conf before anything of it is used; a copy
  that is already in the cache (tools\dl) with the right checksum is not downloaded again. The same rules as
  KiteOS's scripts/fetch-phone-tools.sh. Works in Windows PowerShell 5.1 and PowerShell 7.

  tools\fetch-tools.ps1 [-Dest <folder>] [-Cache <folder>]
#>
param(
    [string]$Dest = (Join-Path $PSScriptRoot 'bundle'),
    [string]$Cache = (Join-Path $PSScriptRoot 'dl')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$conf = @{}
foreach ($line in Get-Content (Join-Path $PSScriptRoot 'tools.conf')) {
    if ($line -match '^\s*([A-Z0-9_]+)=(.*)$') { $conf[$Matches[1]] = $Matches[2].Trim() }
}
$scrcpyUrl = "https://github.com/Genymobile/scrcpy/releases/download/v$($conf.SCRCPY_VERSION)/$($conf.SCRCPY_ASSET)"
$maxBytes = 100MB

function Fail([string]$why) { throw "fetch-tools: $why" }

function Get-Checked([string]$url, [string]$file, [string]$sha) {
    if ((Test-Path $file) -and ((Get-FileHash $file -Algorithm SHA256).Hash -eq $sha)) { return }
    $part = "$file.part"
    Remove-Item $part -ErrorAction SilentlyContinue
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $part -UseBasicParsing
    if ((Get-Item $part).Length -gt $maxBytes) { Remove-Item $part; Fail "$url is larger than expected" }
    if ((Get-FileHash $part -Algorithm SHA256).Hash -ne $sha) {
        Remove-Item $part
        Fail "$(Split-Path $file -Leaf) does not match the checksum in tools.conf; nothing was changed"
    }
    Move-Item $part $file -Force
}

New-Item -ItemType Directory -Force $Cache | Out-Null
$zip = Join-Path $Cache $conf.SCRCPY_ASSET
Get-Checked $scrcpyUrl $zip $conf.SCRCPY_SHA256.ToUpperInvariant()
$apkName = Split-Path $conf.COMPANION_URL -Leaf
$apk = Join-Path $Cache $apkName
Get-Checked $conf.COMPANION_URL $apk $conf.COMPANION_SHA256.ToUpperInvariant()

$work = Join-Path ([IO.Path]::GetTempPath()) ("kitephone-tools-" + [guid]::NewGuid().ToString('n'))
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # ZipFile.ExtractToDirectory refuses entries that would land outside $work.
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $work)
    $top = $work
    $tops = @(Get-ChildItem $work)
    if ($tops.Count -eq 1 -and $tops[0].PSIsContainer) { $top = $tops[0].FullName }

    $wanted = 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'scrcpy.exe', 'scrcpy-server', 'SDL3.dll',
              'libusb-1.0.dll', 'avcodec-*.dll', 'avformat-*.dll', 'avutil-*.dll', 'swresample-*.dll'
    $new = "$Dest.new"
    Remove-Item $new -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force (Join-Path $new 'licences') | Out-Null
    foreach ($w in $wanted) {
        $found = @(Get-ChildItem $top -Filter $w -File)
        if ($found.Count -eq 0) { Fail "the release is missing $w" }
        $found | Copy-Item -Destination $new
    }
    Copy-Item (Join-Path $top 'LICENSE.txt') (Join-Path $new 'licences\scrcpy-LICENSE.txt')
    Copy-Item $apk (Join-Path $new 'kite-phone-companion.apk')

    @"
The phone tools KiteOS Phone uses.

scrcpy $($conf.SCRCPY_VERSION), from its maker's release $($conf.SCRCPY_ASSET)
(https://github.com/Genymobile/scrcpy, Apache License 2.0; built with SDL3, FFmpeg and libusb), with
adb.exe from Google's Android platform-tools as scrcpy's release carries it.
SHA-256 of the release file: $($conf.SCRCPY_SHA256)

kite-phone-companion.apk: $($conf.COMPANION_URL)
SHA-256: $($conf.COMPANION_SHA256)
"@ | Set-Content -Encoding UTF8 (Join-Path $new 'README.txt')

    Remove-Item $Dest -Recurse -Force -ErrorAction SilentlyContinue
    Move-Item $new $Dest
    Write-Host "Phone tools ready in $Dest"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
