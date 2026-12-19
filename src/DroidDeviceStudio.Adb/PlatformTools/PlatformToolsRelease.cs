namespace DroidDeviceStudio.Adb.PlatformTools;

/// <summary>
/// One platform-tools build from Google's repository. The app downloads exactly this file at first start
/// (we don't redistribute Google's binaries) and checks size and SHA-256 before using it.
/// </summary>
public sealed record PlatformToolsRelease(string Version, Uri Url, long Size, string Sha256)
{
    /// <summary>
    /// Update deliberately after a device test: new Version + Url, then size and SHA-256 of the downloaded zip.
    /// Google's repository2-3.xml lists the SHA-1 to cross-check (here 7fea85bc18d0480bc81d3603952d666f49496e5a).
    /// </summary>
    public static PlatformToolsRelease Pinned { get; } = new(
        "37.0.3",
        new Uri("https://dl.google.com/android/repository/platform-tools_r37.0.3-win.zip"),
        8_188_601,
        "89d108360a3bf2924d3bea837239edaccc22fd6ff5befd3787c4348a9fe4f09d");

    /// <summary>Files we use from the zip (folder <c>platform-tools/</c>); everything else stays out.</summary>
    public static IReadOnlyList<string> RequiredFiles { get; } =
        ["adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll", "fastboot.exe", "NOTICE.txt", "source.properties"];
}
