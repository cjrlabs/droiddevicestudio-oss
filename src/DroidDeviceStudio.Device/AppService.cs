using System.Globalization;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Apps;

namespace DroidDeviceStudio.Device;

/// <summary>The packages of one Android user. Actions take the same <see cref="UserId"/>, so they hit that user.</summary>
public sealed record AppList(int UserId, IReadOnlyList<AppPackage> Packages);

public interface IAppService
{
    /// <summary>
    /// All packages installed for the user in front of the device (system apps included; the UI filters), plus the
    /// system apps removed for that user (<see cref="AppPackage.IsRemoved"/>).
    /// Four short shell requests, well under a second over USB even with 500 packages.
    /// </summary>
    Task<AppList> GetPackagesAsync(string serial, CancellationToken cancellationToken);

    /// <summary><c>pm enable</c> / <c>pm disable-user</c>. Data stays; a disabled app doesn't run and leaves the launcher.</summary>
    Task SetEnabledAsync(string serial, int userId, string packageName, bool enabled, CancellationToken cancellationToken);

    /// <summary>
    /// User apps: <c>pm uninstall</c> (removes the app for every user, <paramref name="keepData"/> keeps its data for a
    /// reinstall). System apps: <c>pm uninstall -k --user</c>, which only hides the app from this user; the APK stays
    /// in the system partition and a factory reset brings it back.
    /// </summary>
    Task UninstallAsync(string serial, int userId, AppPackage app, bool keepData, CancellationToken cancellationToken);

    /// <summary><c>pm install-existing --user</c>: brings back a system app removed for this user, with a fresh state.</summary>
    Task RestoreAsync(string serial, int userId, string packageName, CancellationToken cancellationToken);
}

public sealed class AppService(IAdbShell shell) : IAppService
{
    public async Task<AppList> GetPackagesAsync(string serial, CancellationToken cancellationToken)
    {
        var userId = await GetCurrentUserAsync(serial, cancellationToken).ConfigureAwait(false);
        var packages = AppParsers.ParsePackages(
            (await shell.RunAsync(serial, "dumpsys package packages", cancellationToken).ConfigureAwait(false)).Output, userId, includeRemoved: true);

        // Disabled state and sizes are a bonus: without them the list still works.
        try
        {
            var disabled = await shell.RunAsync(serial, $"pm list packages -d --user {User(userId)}", cancellationToken).ConfigureAwait(false);
            packages = AppParsers.WithDisabled(packages, AppParsers.ParsePackageList(disabled.Output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Recorded in the command log.
        }

        try
        {
            var disk = await shell.RunAsync(serial, "dumpsys diskstats", cancellationToken).ConfigureAwait(false);
            packages = AppParsers.WithSizes(packages, AppParsers.ParseAppSizes(disk.Output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Recorded in the command log.
        }

        return new AppList(userId, [.. packages.OrderBy(p => p.PackageName, StringComparer.Ordinal)]);
    }

    public Task SetEnabledAsync(string serial, int userId, string packageName, bool enabled, CancellationToken cancellationToken)
    {
        RequireValidName(packageName);
        var verb = enabled ? "enable" : "disable-user";
        return RunPmAsync(serial, $"pm {verb} --user {User(userId)} {packageName}", cancellationToken);
    }

    public Task UninstallAsync(string serial, int userId, AppPackage app, bool keepData, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        RequireValidName(app.PackageName);
        var command = app.IsSystem
            ? $"pm uninstall -k --user {User(userId)} {app.PackageName}"
            : $"pm uninstall {(keepData ? "-k " : "")}{app.PackageName}";
        return RunPmAsync(serial, command, cancellationToken);
    }

    public Task RestoreAsync(string serial, int userId, string packageName, CancellationToken cancellationToken)
    {
        RequireValidName(packageName);
        return RunPmAsync(serial, $"pm install-existing --user {User(userId)} {packageName}", cancellationToken);
    }

    private async Task RunPmAsync(string serial, string command, CancellationToken cancellationToken)
    {
        var output = (await shell.RunAsync(serial, command, cancellationToken).ConfigureAwait(false)).Output;
        var result = AppParsers.ParsePmResult(output);
        if (!result.Succeeded)
        {
            throw new AppOperationException(result.FailureCode, result.Message ?? result.FailureCode ?? output.Trim());
        }
    }

    /// <summary>
    /// The name goes into a shell command line. Android package names are [A-Za-z0-9_.] only; anything else would be
    /// a bug or a crafted value, so refuse instead of quoting.
    /// </summary>
    internal static void RequireValidName(string packageName)
    {
        if (string.IsNullOrEmpty(packageName) || !packageName.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_'))
        {
            throw new ArgumentException($"Not a package name: {packageName}", nameof(packageName));
        }
    }

    private static string User(int userId) => userId.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The foreground user (0 unless a secondary user is active). Falls back to 0: on most phones that is the only
    /// user, and a wrong guess shows the wrong list, which the user would notice, instead of nothing.
    /// </summary>
    private async Task<int> GetCurrentUserAsync(string serial, CancellationToken cancellationToken)
    {
        try
        {
            var output = (await shell.RunAsync(serial, "am get-current-user", cancellationToken).ConfigureAwait(false)).Output.Trim();
            return int.TryParse(output, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id >= 0 ? id : 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
    }
}
