<#
.SYNOPSIS
  Builds the portable KiteOS Phone for Windows: runs the tests, publishes the single-file exe, puts the phone
  tools beside it and zips the folder.

.DESCRIPTION
  out\KitePhone-<version>-win-x64\            the portable folder (run KitePhone.exe from anywhere)
      KitePhone.exe
      tools\  adb.exe, scrcpy.exe, scrcpy-server, kite-phone-companion.apk, DLLs, licences\
      LICENSE.txt, README.txt
  out\KitePhone-<version>-win-x64.zip

  build.ps1 [-SkipTests] [-NoZip]
#>
param([switch]$SkipTests, [switch]$NoZip)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$root = $PSScriptRoot
$proj = Join-Path $root 'src\KitePhone\KitePhone.csproj'
[xml]$csproj = Get-Content $proj
$version = ($csproj.Project.PropertyGroup | Where-Object { $_['Version'] } | Select-Object -First 1).Version
if (-not $version) { throw 'no <Version> in KitePhone.csproj' }

if (-not $SkipTests) {
    dotnet run --project (Join-Path $root 'tests\KitePhone.Tests') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'tests failed' }
}

& (Join-Path $root 'tools\fetch-tools.ps1')

$out = Join-Path $root 'out'
$name = "KitePhone-$version-win-x64"
$folder = Join-Path $out $name
$publish = Join-Path $out 'publish'
Remove-Item $publish, $folder -Recurse -Force -ErrorAction SilentlyContinue

dotnet publish $proj -c Release -o $publish -nologo
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

New-Item -ItemType Directory -Force $folder | Out-Null
Copy-Item (Join-Path $publish 'KitePhone.exe') $folder
Copy-Item (Join-Path $root 'tools\bundle') (Join-Path $folder 'tools') -Recurse
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $folder 'LICENSE.txt')
Copy-Item (Join-Path $root 'docs\USING.md') (Join-Path $folder 'README.txt')

if (-not $NoZip) {
    $zip = "$folder.zip"
    Remove-Item $zip -ErrorAction SilentlyContinue
    Compress-Archive -Path $folder -DestinationPath $zip
    Write-Host "Built $zip"
}
Write-Host "Portable folder: $folder"
