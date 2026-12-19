<#
.SYNOPSIS
  Builds the companion APK and puts it where the Windows app embeds it: artifacts/companion/.

.DESCRIPTION
  Output:
    artifacts/companion/dds-companion.apk   the signed release APK
    artifacts/companion/dds-companion.json  {"versionCode":N,"sha256":"…"} for the PC side
    artifacts/companion/dds-wipe.apk        the erase helper (targetSdk 33, installed only to erase the phone)

  Signs with the companion key (build/new-companion-key.ps1). -Dev signs with the debug key instead: fine on your
  own devices, never for a release (Android refuses to update a debug-signed companion with the real one; the PC
  app then reinstalls it).

.EXAMPLE
  pwsh build/build-companion.ps1
  pwsh build/build-companion.ps1 -Dev
#>
[CmdletBinding()]
param(
    [switch]$Dev
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$pins = Get-Content (Join-Path $PSScriptRoot 'android-toolchain.json') -Raw | ConvertFrom-Json
$root = Join-Path $env:LOCALAPPDATA 'DroidDeviceStudio-build\android'
$env:JAVA_HOME = Join-Path $root $pins.jdk.folder
$env:ANDROID_HOME = Join-Path $root 'sdk'
$gradle = Join-Path $root "$($pins.gradle.folder)\bin\gradle.bat"
if (-not (Test-Path $gradle)) { throw 'Android toolchain missing. Run build/setup-android.ps1 first.' }

$keystore = Join-Path $env:APPDATA 'DroidDeviceStudio-release\companion.p12'
if (-not $Dev) {
    if (-not (Test-Path $keystore)) { throw 'No companion key. Create it with build/new-companion-key.ps1 (or build with -Dev).' }
    $protected = [System.IO.File]::ReadAllBytes("$keystore.pass")
    $env:DDS_COMPANION_KEYSTORE = $keystore
    $env:DDS_COMPANION_KEYSTORE_PASSWORD = [System.Text.Encoding]::UTF8.GetString(
        [System.Security.Cryptography.ProtectedData]::Unprotect($protected, $null, 'CurrentUser'))
}

try {
    Push-Location (Join-Path $repo 'companion')
    & $gradle --no-daemon -q clean assembleRelease
    if ($LASTEXITCODE -ne 0) { throw 'Gradle build failed.' }
}
finally {
    Pop-Location
    Remove-Item Env:DDS_COMPANION_KEYSTORE, Env:DDS_COMPANION_KEYSTORE_PASSWORD -ErrorAction SilentlyContinue
}

$apk = Join-Path $repo 'companion\app\build\outputs\apk\release\app-release.apk'
$wipeApk = Join-Path $repo 'companion\wipe\build\outputs\apk\release\wipe-release.apk'
$apksigner = Join-Path $env:ANDROID_HOME 'build-tools\37.0.0\apksigner.bat'
$cert = & $apksigner verify --print-certs $apk
if ($LASTEXITCODE -ne 0) { throw 'apksigner: the APK is not validly signed.' }
& $apksigner verify $wipeApk
if ($LASTEXITCODE -ne 0) { throw 'apksigner: the erase helper is not validly signed.' }

# versionCode straight from the build file: the PC installs when the device has a lower one.
$gradleFile = Get-Content (Join-Path $repo 'companion\app\build.gradle.kts') -Raw
if ($gradleFile -notmatch 'versionCode\s*=\s*(\d+)') { throw 'versionCode not found in companion/app/build.gradle.kts' }
$versionCode = [int]$Matches[1]

$out = Join-Path $repo 'artifacts\companion'
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item $apk (Join-Path $out 'dds-companion.apk') -Force
Copy-Item $wipeApk (Join-Path $out 'dds-wipe.apk') -Force
$sha256 = (Get-FileHash (Join-Path $out 'dds-companion.apk') -Algorithm SHA256).Hash.ToLowerInvariant()
@{ versionCode = $versionCode; sha256 = $sha256; debugSigned = [bool]$Dev } | ConvertTo-Json | Set-Content (Join-Path $out 'dds-companion.json')

Write-Host "Companion $versionCode built$(if ($Dev) { ' (debug key)' }): $out"
$cert | Select-String 'SHA-256 digest' | ForEach-Object { Write-Host "  $($_.Line.Trim())" }
