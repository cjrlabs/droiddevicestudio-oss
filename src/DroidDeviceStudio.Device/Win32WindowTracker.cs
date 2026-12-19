using System.Diagnostics;
using System.Runtime.InteropServices;
using DroidDeviceStudio.Core.Mirroring;

namespace DroidDeviceStudio.Device;

/// <summary>
/// Reads a window's content area with user32 in physical pixels (the app is per-monitor DPI aware), which is what
/// scrcpy's <c>--window-x/-y/-width/-height</c> take.
/// </summary>
public sealed partial class Win32WindowTracker : IWindowTracker
{
    private const int GwlStyle = -16;
    private const long WsCaption = 0x00C00000;
    private const uint MonitorDefaultToNull = 0;

    public WindowBounds? Read(int processId)
    {
        nint window;
        try
        {
            using var process = Process.GetProcessById(processId);
            window = process.MainWindowHandle;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null; // exited
        }

        // Minimized, maximized or full screen (no title bar): keep the last normal position instead.
        if (window == 0 || IsIconic(window) || IsZoomed(window) || (GetWindowLongPtr(window, GwlStyle) & WsCaption) != WsCaption)
        {
            return null;
        }

        var origin = default(Point);
        if (!GetClientRect(window, out var client) || !ClientToScreen(window, ref origin))
        {
            return null;
        }

        var width = client.Right - client.Left;
        var height = client.Bottom - client.Top;
        return width > 0 && height > 0 ? new WindowBounds(origin.X, origin.Y, width, height) : null;
    }

    public bool IsOnScreen(WindowBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);

        // The strip just above the content holds the title bar: it must be reachable to move the window.
        var top = new Rect { Left = bounds.X, Top = bounds.Y - 30, Right = bounds.X + bounds.Width, Bottom = bounds.Y + 10 };
        return MonitorFromRect(ref top, MonitorDefaultToNull) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(nint window);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial long GetWindowLongPtr(nint window, int index);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint window, ref Point point);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint MonitorFromRect(ref Rect rect, uint flags);
}
