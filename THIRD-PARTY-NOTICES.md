# Third-party notices

DroidDevice Studio is free software by CJR Labs, licensed under the GNU General Public License v3.0 (`LICENSE.txt`
next to the application). Source code: https://github.com/cjrlabs/DroidDeviceStudio-OSS. It includes the third-party
components listed below. Each one remains
under its own license; the full license texts are in the `licenses` folder next to the application.

## 1. Compiled into DroidDeviceStudio.exe (.NET / NuGet)

The application is compiled with .NET Native AOT, so the following libraries are part of the executable.

| Component | Version | License | License text |
|---|---|---|---|
| .NET runtime and libraries (incl. Microsoft.Extensions.*, System.Diagnostics.EventLog) | 10.0 | MIT | dotnet-runtime.txt, dotnet-runtime-THIRD-PARTY-NOTICES.txt |
| AdvancedSharpAdbClient (talks to the adb server) | 3.7.17 | Apache-2.0 | Apache-2.0.txt |
| Avalonia (Avalonia, .Desktop, .Win32, .Skia, .HarfBuzz, .Themes.Fluent, .Fonts.Inter, …) | 12.1.6 | MIT | Avalonia.txt |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | CommunityToolkit.txt |
| SkiaSharp | 3.119.4 | MIT | SkiaSharp.txt |
| HarfBuzzSharp | 8.3.1.3 | MIT | HarfBuzzSharp.txt |
| MicroCom.Runtime | 0.11.6 | MIT | MicroCom.txt |
| QRCoder (QR code for wireless pairing) | 1.9.0 | MIT | QRCoder.txt |
| Tmds.DBus.Protocol | 0.94.1 | MIT | Tmds.DBus.txt |
| Serilog, Serilog.Extensions.Hosting/Logging, Serilog.Sinks.Console/File | 4.4.0 / 10.0.0 / 6.1.1 / 7.0.0 | Apache-2.0 | Apache-2.0.txt |
| Velopack (installer and updates) | 1.2.161 | MIT | Velopack.txt |
| Windows SDK projection for .NET (Microsoft.Windows.SDK.NET, used for photos over MTP) | 10.0.19041 | MIT | dotnet-runtime.txt |

## 2. Native graphics libraries (from NuGet)

| Component | Files | License | License text |
|---|---|---|---|
| Skia (via SkiaSharp) | libSkiaSharp.dll | BSD-3-Clause and others | Skia-HarfBuzz-native-THIRD-PARTY-NOTICES.txt |
| HarfBuzz (via HarfBuzzSharp) | libHarfBuzzSharp.dll | MIT ("Old MIT") and others | Skia-HarfBuzz-native-THIRD-PARTY-NOTICES.txt |
| ANGLE (via Avalonia.Angle.Windows.Natives) | av_libglesv2.dll | BSD-3-Clause | ANGLE.txt |

## 3. Companion app (embedded in DroidDeviceStudio.exe)

The small Android helper app that DroidDevice Studio installs on the phone is CJR Labs' own code. It contains the parts
of the Kotlin standard library it uses.

| Component | License | License text |
|---|---|---|
| Kotlin standard library (JetBrains) | Apache-2.0 | Apache-2.0.txt |

## 4. Font

| Component | Used for | License | License text |
|---|---|---|---|
| Inter (via Avalonia.Fonts.Inter; Inter Display outlines in the logo wordmark) | user interface font, logo | SIL Open Font License 1.1 | Inter-OFL-1.1.txt |

## 5. Downloaded at runtime, not distributed with the app

DroidDevice Studio does not ship these files. It downloads them from their publishers on your PC, only when needed.

| Component | Source | Terms |
|---|---|---|
| Android SDK Platform-Tools (adb, fastboot) | https://dl.google.com/android/repository/ (pinned version, SHA-256 checked) | Android Software Development Kit License Agreement, https://developer.android.com/studio/terms |
| Google Play supported devices list (device names) | https://storage.googleapis.com/play_public/supported_devices.csv | Published by Google for Google Play |
| scrcpy 5.0.1 (screen mirroring and recording; its Windows build includes FFmpeg, SDL and libusb) | https://github.com/Genymobile/scrcpy/releases (pinned version, SHA-256 checked), when mirroring is first used | Apache-2.0 (scrcpy, LICENSE.txt in the downloaded folder); FFmpeg and libusb LGPL-2.1, SDL zlib |
| Samsung Android USB Driver for Windows | https://developer.samsung.com/android-usb-driver, only when you choose to install it | Samsung's license terms, shown by its installer |

Android is a trademark of Google LLC. Samsung and Galaxy are trademarks of Samsung Electronics Co., Ltd.
DroidDevice Studio is not affiliated with Google or Samsung.
