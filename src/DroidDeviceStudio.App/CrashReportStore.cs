using System.Globalization;
using System.Runtime.InteropServices;
using DroidDeviceStudio.Core.Privacy;

namespace DroidDeviceStudio.App;

/// <summary>
/// Keeps the report of the last crash of this app (one file, the newest wins) until the user sends or discards it.
/// Written from the crash handlers, so it must never throw.
/// </summary>
internal static class CrashReportStore
{
    public static string FilePath { get; } = Path.Combine(AppPaths.DataDirectory, "crash", "last-crash.txt");

    public static void Write(Exception? error)
    {
        if (error is null)
        {
            return;
        }

        try
        {
            var report = AppCrashReports.Build(
                error,
                typeof(CrashReportStore).Assembly.GetName().Version?.ToString(3) ?? "?",
                RuntimeInformation.OSDescription,
                CultureInfo.CurrentUICulture.Name,
                DateTimeOffset.UtcNow,
                [Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName]);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, report);
        }
#pragma warning disable CA1031 // The app is going down anyway; a failed report must not hide the real error.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>The waiting report, or null.</summary>
    public static string? Read()
    {
        try
        {
            return File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Delete()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
