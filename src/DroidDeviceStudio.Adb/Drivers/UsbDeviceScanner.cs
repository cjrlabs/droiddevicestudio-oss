using System.Runtime.InteropServices;
using DroidDeviceStudio.Core.Drivers;

namespace DroidDeviceStudio.Adb.Drivers;

/// <summary>Present USB device nodes via cfgmgr32 (no admin rights needed).</summary>
public sealed unsafe partial class UsbDeviceScanner : IUsbDeviceScanner
{
    private const uint CrSuccess = 0;
    private const uint CrBufferSmall = 0x1A;
    private const uint FilterEnumerator = 0x1;
    private const uint FilterPresent = 0x100;
    private const uint DnHasProblem = 0x400;
    private const uint InterfaceListPresent = 0x0;

    // DEVPKEY_Device_DeviceDesc / DEVPKEY_Device_FriendlyName
    private static readonly Guid DevicePropertyGroup = new("a45c254e-df1c-4efd-8020-67d146a850e0");

    // DEVPKEY_Device_BusReportedDeviceDesc (pid 4): the USB iProduct string.
    private static readonly Guid BusReportedGroup = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2");

    public IReadOnlyList<UsbDeviceNode> Scan()
    {
        var nodes = new List<UsbDeviceNode>();
        foreach (var id in DeviceIds())
        {
            if (CM_Locate_DevNode(out var devInst, id, 0) != CrSuccess)
            {
                continue;
            }

            int? problem = CM_Get_DevNode_Status(out var status, out var code, devInst, 0) == CrSuccess && (status & DnHasProblem) != 0
                ? (int)code
                : null;
            var isAdb = StringListProperty(devInst, 4).Any(DriverCheck.IsAdbCompatibleId);
            nodes.Add(new UsbDeviceNode(
                id,
                StringProperty(devInst, 14) ?? StringProperty(devInst, 2),
                problem,
                isAdb,
                isAdb && HasAdbDeviceInterface(id),
                id.Contains("&MI_", StringComparison.OrdinalIgnoreCase) ? null : StringProperty(devInst, 4, BusReportedGroup)));
        }

        return nodes;
    }

    private static List<string> DeviceIds()
    {
        const uint flags = FilterEnumerator | FilterPresent;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (CM_Get_Device_ID_List_Size(out var length, "USB", flags) != CrSuccess || length == 0)
            {
                return [];
            }

            var buffer = new char[length];
            uint result;
            fixed (char* p = buffer)
            {
                result = CM_Get_Device_ID_List("USB", p, length, flags);
            }

            // Devices can arrive between the two calls.
            if (result == CrBufferSmall)
            {
                continue;
            }

            return result == CrSuccess
                ? [.. new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)]
                : [];
        }

        return [];
    }

    /// <summary>Whether a driver registered the ADB device interface for this node (what adb.exe enumerates).</summary>
    private static bool HasAdbDeviceInterface(string deviceId)
    {
        var guid = DriverCheck.AdbInterfaceGuid;
        // The list is double-NUL terminated: length 1 means empty.
        return CM_Get_Device_Interface_List_Size(out var length, &guid, deviceId, InterfaceListPresent) == CrSuccess && length > 1;
    }

    /// <summary>DEVPROP_TYPE_STRING_LIST, e.g. the compatible IDs (pid 4).</summary>
    private static string[] StringListProperty(uint devInst, uint pid)
    {
        var key = new DevPropKey { FormatId = DevicePropertyGroup, Pid = pid };
        uint size = 0;
        CM_Get_DevNode_Property(devInst, &key, out _, null, ref size, 0);
        if (size is 0 or > 8192)
        {
            return [];
        }

        var buffer = stackalloc byte[(int)size];
        if (CM_Get_DevNode_Property(devInst, &key, out var type, buffer, ref size, 0) != CrSuccess || type != 0x2012 /* DEVPROP_TYPE_STRING_LIST */)
        {
            return [];
        }

        return new string((char*)buffer, 0, (int)(size / 2)).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string? StringProperty(uint devInst, uint pid, Guid? group = null)
    {
        var key = new DevPropKey { FormatId = group ?? DevicePropertyGroup, Pid = pid };
        uint size = 0;
        CM_Get_DevNode_Property(devInst, &key, out _, null, ref size, 0);
        if (size is 0 or > 4096)
        {
            return null;
        }

        var buffer = stackalloc byte[(int)size];
        if (CM_Get_DevNode_Property(devInst, &key, out var type, buffer, ref size, 0) != CrSuccess || type != 0x12 /* DEVPROP_TYPE_STRING */)
        {
            return null;
        }

        var text = new string((char*)buffer, 0, (int)(size / 2)).TrimEnd('\0').Trim();
        return text.Length > 0 ? text : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid FormatId;
        public uint Pid;
    }

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint CM_Get_Device_ID_List_Size(out uint length, string? filter, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint CM_Get_Device_ID_List(string? filter, char* buffer, uint length, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint CM_Get_Device_Interface_List_Size(out uint length, Guid* interfaceClass, string? deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint CM_Locate_DevNode(out uint devInst, string deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint CM_Get_DevNode_Property(uint devInst, DevPropKey* key, out uint type, byte* buffer, ref uint size, uint flags);
}
