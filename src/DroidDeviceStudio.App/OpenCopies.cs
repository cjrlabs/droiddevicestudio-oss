using System.Runtime.InteropServices;

namespace DroidDeviceStudio.App;

/// <summary>
/// Files from the device opened on the PC: a copy in the temp folder, opened with the Windows default program.
/// Programs and scripts are never started this way (a file on a phone can come from anywhere).
/// </summary>
internal static partial class OpenCopies
{
    /// <summary>Our own list on top of Windows' (<c>AssocIsDangerous</c>), in case a type isn't registered there.</summary>
    private static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".hta", ".msi", ".msp", ".msix", ".appx", ".appinstaller", ".lnk", ".url", ".reg", ".cpl", ".dll", ".sys",
        ".jar", ".application", ".gadget", ".inf", ".scf", ".settingcontent-ms", ".library-ms", ".search-ms", ".xll",
    };

    public static string Root => Path.Combine(Path.GetTempPath(), "DroidDeviceStudio", "open");

    /// <summary>True when the file may be opened with its default program: it has a type, and that type runs no code.</summary>
    public static bool IsSafeToOpen(string name)
    {
        var extension = Path.GetExtension(name);
        if (extension.Length < 2 || Blocked.Contains(extension))
        {
            return false;
        }

        try
        {
            return !AssocIsDangerous(extension);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return true;
        }
    }

    /// <summary>A fresh folder per opened file: the last copy may still be open in its program.</summary>
    public static string NewFolder()
    {
        var folder = Path.Combine(Root, Path.GetRandomFileName());
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Best effort: a copy still open in its program stays until the next start.</summary>
    public static void Clean()
    {
        if (!Directory.Exists(Root))
        {
            return;
        }

        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    [LibraryImport("shlwapi.dll", EntryPoint = "AssocIsDangerous", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssocIsDangerous(string assoc);
}
