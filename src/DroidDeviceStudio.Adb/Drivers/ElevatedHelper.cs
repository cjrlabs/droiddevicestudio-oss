using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using DroidDeviceStudio.Core.Drivers;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DroidDeviceStudio.Adb.Drivers;

/// <summary>
/// The jobs the app's own exe does when started as administrator by <see cref="ElevatedLauncher"/>. No UI, no
/// host, no logging: each verb does one thing and ends with an exit code (<see cref="ElevatedExitCodes"/>). Nothing
/// from the caller is trusted: the Samsung installer is checked again against the pinned values compiled in here,
/// and the instance ID must name a present ADB interface.
/// </summary>
public static unsafe partial class ElevatedHelper
{
    public const string InstallSamsungDriver = "--elevated-install-samsung-driver";
    public const string FixAdbInterface = "--elevated-fix-adb-interface";

    /// <summary>The exit code when <paramref name="args"/> is a helper call, else null (normal start).</summary>
    public static int? TryRun(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0 || !args[0].StartsWith("--elevated-", StringComparison.Ordinal))
        {
            return null;
        }

        if (args.Length != 2)
        {
            return ElevatedExitCodes.BadArguments;
        }

        try
        {
            return args[0] switch
            {
                InstallSamsungDriver => InstallSamsung(args[1], SamsungDriverPackage.Current),
                FixAdbInterface => FixAdb(args[1]),
                _ => ElevatedExitCodes.BadArguments,
            };
        }
#pragma warning disable CA1031 // The helper's only output is its exit code.
        catch (Exception)
#pragma warning restore CA1031
        {
            return ElevatedExitCodes.Failed;
        }
    }

    // ---- Samsung driver ----

    /// <summary>
    /// Copies the installer into a folder only administrators can write, checks that copy (size, SHA-256, Samsung
    /// signature) and runs exactly it. The downloaded file stays in the user's folder, where it could be swapped
    /// between the app's check and the start; the copy can't.
    /// </summary>
    private static int InstallSamsung(string source, SamsungDriverPackage package)
    {
        if (!Path.IsPathFullyQualified(source) || !File.Exists(source))
        {
            return ElevatedExitCodes.BadArguments;
        }

        var folder = CreateAdminOnlyFolder();
        try
        {
            var copy = Path.Combine(folder, "samsung-usb-driver.exe");
            using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var to = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (from.Length != package.Size)
                {
                    return ElevatedExitCodes.Mismatch;
                }

                from.CopyTo(to);
            }

            var check = SamsungUsbDriverInstaller.Check(copy, package);
            if (check != 0)
            {
                return check;
            }

            using var process = Process.Start(new ProcessStartInfo(copy, "/S") { UseShellExecute = false, WorkingDirectory = folder });
            if (process is null)
            {
                return ElevatedExitCodes.Failed;
            }

            process.WaitForExit();
            return process.ExitCode;
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// A new folder under %windir%\Temp, created with an ACL for SYSTEM and Administrators only. Users may create
    /// folders in %windir%\Temp but can't rename or delete other ones; the random name can't be taken in advance.
    /// </summary>
    private static string CreateAdminOnlyFolder()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "DroidDeviceStudio-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(path))
        {
            throw new IOException("The folder already exists.");
        }

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        security.SetOwner(admins);
        foreach (var sid in new[] { admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
        {
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        new DirectoryInfo(path).Create(security);
        return path;
    }

    // ---- ADB interface without the ADB device interface GUID ----

    private const uint CrSuccess = 0;
    private const uint CmRegistryHardware = 0;
    private const uint RegDispositionOpenAlways = 0;
    private const uint KeyQueryAndSet = 0x0001 | 0x0002;

    /// <summary>
    /// Windows bound the phone's ADB interface to its generic WinUSB driver without registering the interface GUID
    /// adb.exe looks for. WinUSB reads that GUID from the interface's "Device Parameters" key
    /// (DeviceInterfaceGUIDs): write it there and restart the interface, then adb sees the phone.
    /// </summary>
    private static int FixAdb(string instanceId)
    {
        if (!DriverCheck.IsInterfaceInstanceId(instanceId))
        {
            return ElevatedExitCodes.BadArguments;
        }

        // Only a present ADB interface whose driver works: never touch another device.
        var node = new UsbDeviceScanner().Scan().FirstOrDefault(n => string.Equals(n.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
        if (node is not { IsAdbInterface: true, ProblemCode: null })
        {
            return ElevatedExitCodes.NotAnAdbInterface;
        }

        if (node.HasAdbDeviceInterface)
        {
            return 0;
        }

        if (CM_Locate_DevNode(out var devInst, instanceId, 0) != CrSuccess
            || CM_Open_DevNode_Key(devInst, KeyQueryAndSet, 0, RegDispositionOpenAlways, out var handle, CmRegistryHardware) != CrSuccess)
        {
            return ElevatedExitCodes.Failed;
        }

        using (var key = RegistryKey.FromHandle(new SafeRegistryHandle(handle, ownsHandle: true)))
        {
            var guid = DriverCheck.AdbInterfaceGuid.ToString("B").ToUpperInvariant();
            var existing = key.GetValue("DeviceInterfaceGUIDs") as string[] ?? [];
            if (!existing.Contains(guid, StringComparer.OrdinalIgnoreCase))
            {
                key.SetValue("DeviceInterfaceGUIDs", (string[])[.. existing, guid], RegistryValueKind.MultiString);
            }
        }

        // WinUSB reads the value when the interface starts.
        var pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        using var restart = Process.Start(new ProcessStartInfo(pnputil) { ArgumentList = { "/restart-device", instanceId }, UseShellExecute = false, CreateNoWindow = true });
        if (restart is null)
        {
            return ElevatedExitCodes.Replug;
        }

        restart.WaitForExit();
        return restart.ExitCode == 0 ? 0 : ElevatedExitCodes.Replug;
    }

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint CM_Locate_DevNode(out uint devInst, string deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint CM_Open_DevNode_Key(uint devInst, uint samDesired, uint hardwareProfile, uint disposition, out nint key, uint flags);
}
