namespace DroidDeviceStudio.App;

/// <summary>
/// Well-known folders under LocalAppData. App data lives apart from the install folder and survives
/// uninstalling. Paths handed to adb must work with non-ASCII Windows user names (see docs/TODO.md).
/// </summary>
internal static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DroidDeviceStudio");

    public static string LogDirectory { get; } = Path.Combine(DataDirectory, "logs");
}
