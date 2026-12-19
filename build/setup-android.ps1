<#
.SYNOPSIS
  Installs the pinned toolchain for the companion app: JDK 17, Gradle and the Android SDK command-line tools.

.DESCRIPTION
  Everything goes to %LocalAppData%\DroidDeviceStudio-build\android, nothing is installed system-wide and no
  Android Studio is needed. Versions and SHA-256 come from build/android-toolchain.json; a download with another
  hash is refused. Running it again only fetches what is missing.

  The Android SDK packages (platform, build tools) are under Google's Android SDK license
  (https://developer.android.com/studio/terms). The script installs them only with -AcceptAndroidSdkLicenses, so the
  acceptance is yours. Since command-line tools 24, sdkmanager forwards to the new "android" CLI
  (bin\android.exe, package names with "/" instead of ";"); this script calls that directly.

.EXAMPLE
  pwsh build/setup-android.ps1 -AcceptAndroidSdkLicenses
#>
[CmdletBinding()]
param(
    [switch]$AcceptAndroidSdkLicenses
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$pins = Get-Content (Join-Path $PSScriptRoot 'android-toolchain.json') -Raw | ConvertFrom-Json
$root = Join-Path $env:LOCALAPPDATA 'DroidDeviceStudio-build\android'
$downloads = Join-Path $root 'downloads'
New-Item -ItemType Directory -Force $downloads | Out-Null

function Get-Pinned([string]$name, [string]$url, [string]$sha256) {
    $file = Join-Path $downloads $name
    if ((Test-Path $file) -and (Get-FileHash $file -Algorithm SHA256).Hash -eq $sha256) {
        return $file
    }

    Write-Host "Downloading $name …"
    Invoke-WebRequest -Uri $url -OutFile $file
    $actual = (Get-FileHash $file -Algorithm SHA256).Hash
    if ($actual -ne $sha256) {
        Remove-Item $file
        throw "$name has SHA-256 $actual, expected $sha256. Refusing to use it."
    }

    return $file
}

function Expand-Once([string]$zip, [string]$target) {
    if (Test-Path $target) { return }
    $temp = "$target.tmp"
    if (Test-Path $temp) { Remove-Item -Recurse -Force $temp }
    Expand-Archive $zip $temp
    $inner = Get-ChildItem $temp -Directory
    if ($inner.Count -ne 1) { throw "Unexpected layout in $zip" }
    Move-Item $inner[0].FullName $target
    Remove-Item -Recurse -Force $temp
}

# JDK and Gradle: one top-level folder each.
$jdkDir = Join-Path $root $pins.jdk.folder
Expand-Once (Get-Pinned 'jdk.zip' $pins.jdk.url $pins.jdk.sha256) $jdkDir
$gradleDir = Join-Path $root $pins.gradle.folder
Expand-Once (Get-Pinned 'gradle.zip' $pins.gradle.url $pins.gradle.sha256) $gradleDir

# Command-line tools: the SDK expects them under <sdk>/cmdline-tools/latest.
$sdkDir = Join-Path $root 'sdk'
$toolsDir = Join-Path $sdkDir 'cmdline-tools\latest'
New-Item -ItemType Directory -Force (Split-Path $toolsDir) | Out-Null
Expand-Once (Get-Pinned 'cmdline-tools.zip' $pins.cmdlineTools.url $pins.cmdlineTools.sha256) $toolsDir

$env:JAVA_HOME = $jdkDir
# A real exe: no cmd.exe in between that would split arguments at ";".
$android = Join-Path $toolsDir 'bin\android.exe'

function Test-Package([string]$package) {
    Test-Path (Join-Path $sdkDir ($package -replace '[;/]', '\'))
}

$missing = @($pins.sdkPackages | Where-Object { -not (Test-Package $_) })
if ($missing) {
    if (-not $AcceptAndroidSdkLicenses) {
        throw "The Android SDK packages are under Google's Android SDK license (https://developer.android.com/studio/terms). If you accept it, run again with -AcceptAndroidSdkLicenses."
    }

    & $android --sdk=$sdkDir sdk install @($missing | ForEach-Object { $_ -replace ';', '/' })

    # The CLI also exits with 0 when a package name is unknown: check the folders instead.
    $still = @($pins.sdkPackages | Where-Object { -not (Test-Package $_) })
    if ($still) { throw "Not installed: $($still -join ', ')" }
}

Write-Host ''
Write-Host "Android toolchain ready in $root"
Write-Host "  JDK:    $jdkDir"
Write-Host "  Gradle: $gradleDir"
Write-Host "  SDK:    $sdkDir ($($pins.sdkPackages -join ', '))"
