using System.Diagnostics;

namespace DroidDeviceStudio.App;

/// <summary>Opens a web page, file or folder with the Windows default program.</summary>
internal static class UrlLauncher
{
    /// <summary>Only https links we ship (driver pages, help): never a URL that came from a device.</summary>
    public static void Open(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Only https links are opened.", nameof(uri));
        }

        Open(uri.AbsoluteUri);
    }

    /// <summary>Opens Explorer with <paramref name="file"/> selected.</summary>
    public static void ShowInFolder(string file)
    {
        try
        {
            // Explorer wants exactly /select,"path" (its own parser; a fully quoted argument doesn't work).
            // File names can't contain quotes on Windows, so this can't be broken out of.
            Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"/select,\"{file}\"", UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Serilog.Log.Warning("Showing a file in Explorer failed: {Error}", ex.GetType().Name);
        }
    }

    public static void Open(string pathOrUrl)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = pathOrUrl, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            // Nothing to show: Windows has no handler. No path in the log (it can contain the user name).
            Serilog.Log.Warning("Opening a link, file or folder failed: {Error}", ex.GetType().Name);
        }
    }
}
