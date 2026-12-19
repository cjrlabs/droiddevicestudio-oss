# DroidDevice Studio

> What's really going on inside that Android phone?

**[droiddevicestudio.com](https://droiddevicestudio.com)** has the overview, screenshots and changelog.

DroidDevice Studio is a free Windows app for Android phones and tablets. Plug a phone in and it tells you in plain
words what you're holding: model, IMEI, battery health, storage, crashes. It also lets you back up photos, contacts
and messages, manage apps and files, mirror the screen and get a phone ready to sell. Think of the iPhone tools you
may know from repair shops, but for Android, and without the clutter.

[![Latest release](https://img.shields.io/github/v/release/cjrlabs/DroidDeviceStudio-OSS?label=release&color=007f66)](https://github.com/cjrlabs/DroidDeviceStudio-OSS/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/cjrlabs/DroidDeviceStudio-OSS/total?color=007f66)](https://github.com/cjrlabs/DroidDeviceStudio-OSS/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20(x64)-0078d4)](https://github.com/cjrlabs/DroidDeviceStudio-OSS/releases/latest)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

![DroidDevice Studio showing the device page of a Pixel 7](docs/screenshot.webp)

## What it does

- **Device page:** model, processor, storage, RAM, Android version and security update, serial number and IMEI 1/2
  (when Android allows it), plus vendor extras such as region and manufacturing date on Samsung phones.
- **Photos, videos & files:** browse the phone's storage like in Explorer, preview photos and videos, copy files
  either way, open them straight from the phone.
- **Contacts & messages:** view, search and save contacts, SMS, MMS and the call log on your PC; import contacts.
- **Backup:** photos, files, apps, contacts, messages and settings, optionally encrypted. The next backup only copies
  what's new. Browse a backup right in the app.
- **Move to a new phone:** connect both, compare them, copy only what the new one is missing.
- **Screen mirroring:** see and control the phone in a window, record a video. Devices with two screens let you pick one.
- **Diagnostics:** crash reports in plain words, live log, battery report, charging and accessories, storage speed test.
- **Storage:** see what takes up space and clean up.
- **Apps:** install, uninstall, disable, back up APKs. System apps only in expert mode, and always with a warning
  about what happens next.
- **Tools:** connect over Wi-Fi instead of a cable, simulate a location for app testing, erase a phone safely before
  selling it, check and install USB drivers.

Every action has a **Show details** button with the exact commands and their raw output. **Expert mode** (Settings)
unlocks the full device dump, maintenance reboots (bootloader, recovery) and system app removal. Anything a device can't do (no root, Android too old, vendor
restriction) is shown as unavailable, with the reason, instead of failing halfway.

The app is in English and German.

## Install

Download `Setup.exe` from the [latest release](https://github.com/cjrlabs/DroidDeviceStudio-OSS/releases/latest)
and run it. No admin rights, nothing else to install: on first start the app downloads Google's official Android
platform tools from Google (pinned version, checksum verified). A portable ZIP is attached to every release as well.

> The app isn't code-signed, so Windows SmartScreen may warn the first time. Choose **More info → Run anyway**.
> Every release is checked on VirusTotal before it goes up.

On the phone, turn on **USB debugging** (Settings → About phone → tap *Build number* seven times → Developer options).
The app walks you through it when it sees a phone that isn't ready.

**Updates:** the installed app checks this repository's releases at start and asks before it downloads anything. An
update is only installed if its feed carries our signature, so a fork or a hijacked account can't push one.
**Betas** are published as pre-releases here; watch or star the repository to see them. The app never switches to a
beta on its own.

Requires Windows 10 or 11 (x64) and an Android phone or tablet with Android 7.0 or newer.

## How it works

| Part | What it does |
|---|---|
| ADB (Android Debug Bridge) | Everything goes through Google's `adb`, over USB or Wi-Fi. Each command is logged with its output, exit code and duration; that's what **Show details** shows. |
| Companion app | A small app the PC installs on the phone when a feature needs it (contacts, messages, app names and icons, location simulation). It has **no internet permission** and only answers the PC. Source in [`companion/`](companion/). |
| Vendor providers | Samsung, Google and others report things differently. Vendor-specific code lives in its own provider with a generic fallback, so unknown brands still work. |
| [scrcpy](https://github.com/Genymobile/scrcpy) | Screen mirroring and recording. Downloaded on first use (pinned version, checksum verified). |
| [Velopack](https://github.com/velopack/velopack) | Installer and updates from this repository's GitHub releases, with our own ECDSA signature on the feed. |

## Build from source

Requires Windows x64 and the .NET SDK 10 or newer.

```bash
dotnet build DroidDeviceStudio.slnx                       # build everything
dotnet run --project src/DroidDeviceStudio.App            # start the app
dotnet test --solution DroidDeviceStudio.slnx             # tests
dotnet publish src/DroidDeviceStudio.App -c Release -r win-x64 -o artifacts/publish   # Native AOT
```

- The Native AOT publish needs Visual Studio with **Desktop development with C++**.
- The companion app needs the Android toolchain. One script fetches JDK, Android command-line tools and Gradle
  (pinned, checksum verified, no Android Studio):

  ```bash
  pwsh build/setup-android.ps1 -AcceptAndroidSdkLicenses
  pwsh build/build-companion.ps1 -Dev
  ```

  Without it the app still builds and shows the companion features as unavailable.
- Your own builds don't update themselves; updates need the signature of the official releases.

## Caveats

- **IMEI and serial number:** newer Android versions hide them from ADB. On many phones the app gets them anyway;
  where Android refuses, the app says so instead of guessing.
- **Estimates are marked as estimates:** warranty and manufacturing dates derived from serial numbers are educated
  guesses, and the app labels them that way.
- **No root features yet.** Things like partition backups need a rooted test device, which the project doesn't have.
- **Tested on** a Samsung Galaxy Z Flip4, a Google Pixel 7 and an AYN Thor. Other brands go through the generic
  provider; if something looks off on yours, an issue with the device model helps a lot.
- **Windows only.** No macOS or Linux build is planned.

## Privacy

**Your device data stays on your PC.** The app reads it over USB or your local network and processes it locally.
No account, no ads, no telemetry.

**Internet connections** happen only for: update checks (GitHub), Google's platform tools and device name list
(Google), scrcpy on first mirroring (GitHub) and, only if you use it, Samsung's USB driver (Samsung). No device data
is sent along.

**Crash reports** are saved on your PC. You decide whether to send one, by e-mail from your own mail program.

The full privacy policy is on [droiddevicestudio.com](https://droiddevicestudio.com/privacy/).

## Contributing

Issues are welcome: bugs, devices that behave oddly, ideas. DroidDevice Studio is developed in a private repository;
every release lands here as one commit with the complete source, tagged with its version. Pull requests are welcome
too. They are applied by hand and show up with the next release, credited to you.

| Where to start | Role |
|---|---|
| `src/DroidDeviceStudio.App` | Avalonia UI: views, view models (MVVM, compiled bindings only), styles, strings |
| `src/DroidDeviceStudio.Core` | Domain models, interfaces, capability system, parsers for `getprop`/`dumpsys` output |
| `src/DroidDeviceStudio.Adb` | ADB/Fastboot connection, device monitor, command runner, scrcpy |
| `src/DroidDeviceStudio.Device` | Info providers: generic plus vendor-specific |
| `src/DroidDeviceStudio.Backup` | Backup format and encryption |
| `src/DroidDeviceStudio.Mtp` | MTP access |
| `companion/` | Android companion app (Kotlin, no libraries) |
| `tests/` | xUnit tests; parsers run against anonymized real device output |

Ground rules: every device command goes through the command runner, vendor logic goes into a provider (no
`if (brand == "samsung")` in view models), and the code stays Native AOT clean (no reflection-based libraries,
`System.Text.Json` with source generation only). Warnings are errors.

### Translations

Every visible string lives in `src/DroidDeviceStudio.App/Resources/Strings.resx` (English) and `Strings.de.resx`
(German). A new string goes into both. A new language is a new `Strings.<code>.resx` plus an entry in the language
list in Settings.

### Device output

Parser fixtures must not contain real IMEIs, serial numbers, phone numbers or account e-mails. Replace them before
you attach output to an issue or a pull request.

## License

[GNU General Public License v3.0](LICENSE). Copyright © 2026 CJR Labs.

Third-party components keep their own licenses: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and
[licenses/](licenses/). Android is a trademark of Google LLC; other names belong to their owners.

## Credits

Built by [CJR Labs](https://cjrlabs.com), on the shoulders of
[AdvancedSharpAdbClient](https://github.com/SharpAdb/AdvancedSharpAdbClient),
[Avalonia](https://avaloniaui.net),
[scrcpy](https://github.com/Genymobile/scrcpy),
[Velopack](https://github.com/velopack/velopack),
[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet),
[QRCoder](https://github.com/codebude/QRCoder) and the [Inter](https://rsms.me/inter/) typeface.

*Made for everyone who has ever bought a used phone and wondered what they were actually getting.*
