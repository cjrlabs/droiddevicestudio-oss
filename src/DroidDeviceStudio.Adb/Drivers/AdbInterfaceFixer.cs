using DroidDeviceStudio.Core.Drivers;

namespace DroidDeviceStudio.Adb.Drivers;

/// <summary>
/// Repairs an ADB interface that Windows bound to its generic WinUSB driver without the ADB interface GUID
/// (<see cref="DriverProblem.NotUsableByAdb"/>), for any manufacturer: no download, one administrator prompt.
/// Registered after the Samsung installer, so Samsung phones get Samsung's driver first.
/// </summary>
public sealed class AdbInterfaceFixer(ElevatedLauncher launcher) : IDriverInstaller
{
    public string DriverName => "Windows WinUSB (ADB)";

    public long DownloadSize => 0;

    public bool CanInstall(DriverIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return issue.Problem == DriverProblem.NotUsableByAdb && issue.InstanceId is { } id && DriverCheck.IsInterfaceInstanceId(id);
    }

    public Task<DriverInstallResult> InstallAsync(DriverIssue issue, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(issue);
        if (!CanInstall(issue))
        {
            throw new ArgumentException("Only an ADB interface without the ADB interface GUID can be repaired.", nameof(issue));
        }

        progress?.Report(1);
        // The instance ID can identify the phone: the log shows the vendor only.
        return launcher.RunAsync(ElevatedHelper.FixAdbInterface, issue.InstanceId!, $"<{issue.Vendor} ADB interface>", cancellationToken);
    }
}
