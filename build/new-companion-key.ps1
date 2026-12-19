<#
.SYNOPSIS
  Creates the companion app's signing key (once) or restores it from a backup on a new release machine.

.DESCRIPTION
  Android only updates an installed app with an APK signed by the same key. Lose this key and every installed
  companion has to be uninstalled before a new one can go on (the PC app does that by itself, the companion holds no
  user data, but it is still a key you don't want to lose).

  - Keystore: %APPDATA%\DroidDeviceStudio-release\companion.p12 (PKCS#12, alias "companion", RSA 4096, 30 years).
    Protected by a password you choose.
  - The password is stored next to it, encrypted with DPAPI for the current Windows user
    (companion.p12.pass), so release builds don't ask for it.
  - Backup: copy companion.p12 somewhere outside this PC and keep the password in your password manager. The
    keystore file alone is useless without the password.

.EXAMPLE
  pwsh build/new-companion-key.ps1
  pwsh build/new-companion-key.ps1 -Restore D:\backup\companion.p12
#>
[CmdletBinding()]
param(
    [string]$Restore
)

$ErrorActionPreference = 'Stop'
$keyDir = Join-Path $env:APPDATA 'DroidDeviceStudio-release'
$keystore = Join-Path $keyDir 'companion.p12'
$passFile = "$keystore.pass"

if (Test-Path $keystore) {
    throw "A companion key already exists ($keystore). Replacing it would break updates of installed companions, so this script never overwrites it."
}

$pins = Get-Content (Join-Path $PSScriptRoot 'android-toolchain.json') -Raw | ConvertFrom-Json
$keytool = Join-Path $env:LOCALAPPDATA "DroidDeviceStudio-build\android\$($pins.jdk.folder)\bin\keytool.exe"
if (-not (Test-Path $keytool)) {
    throw 'JDK not found. Run build/setup-android.ps1 first.'
}

function Read-Password([string]$prompt) {
    $secure = Read-Host -AsSecureString $prompt
    $plain = [System.Net.NetworkCredential]::new('', $secure).Password
    if ($plain.Length -lt 12) { throw 'Use at least 12 characters.' }
    return $plain
}

New-Item -ItemType Directory -Force $keyDir | Out-Null
if ($Restore) {
    $password = Read-Password 'Keystore password'
    Copy-Item $Restore $keystore
}
else {
    $password = Read-Password 'Choose a keystore password (min. 12 characters)'
    $again = Read-Password 'Repeat the password'
    if ($password -ne $again) { throw 'The passwords do not match.' }
}

# Passed through the environment, never on the command line (visible in the process list).
$env:DDS_KEYSTORE_PASS = $password
try {
    if (-not $Restore) {
        & $keytool -genkeypair -keystore $keystore -storetype PKCS12 -alias companion -keyalg RSA -keysize 4096 `
            -validity 10950 -dname 'CN=DroidDevice Studio Companion, O=cjrlabs' `
            -storepass:env DDS_KEYSTORE_PASS -keypass:env DDS_KEYSTORE_PASS
        if ($LASTEXITCODE -ne 0) { throw 'keytool failed.' }
    }

    # Checks the password and shows the fingerprint (the same for every build signed with this key).
    $listing = & $keytool -list -v -keystore $keystore -alias companion -storepass:env DDS_KEYSTORE_PASS
    if ($LASTEXITCODE -ne 0) {
        if ($Restore) { Remove-Item $keystore }
        throw 'Wrong password or no "companion" key in this keystore.'
    }
}
finally {
    Remove-Item Env:DDS_KEYSTORE_PASS
}

$bytes = [System.Text.Encoding]::UTF8.GetBytes($password)
[System.IO.File]::WriteAllBytes($passFile, [System.Security.Cryptography.ProtectedData]::Protect($bytes, $null, 'CurrentUser'))
[Array]::Clear($bytes)

Write-Host ''
Write-Host "Companion key ready: $keystore"
$listing | Select-String 'SHA256:' | ForEach-Object { Write-Host "  $($_.Line.Trim())" }
if (-not $Restore) {
    Write-Host ''
    Write-Host 'Now back it up: copy companion.p12 outside this PC and keep the password in your password manager.'
}
