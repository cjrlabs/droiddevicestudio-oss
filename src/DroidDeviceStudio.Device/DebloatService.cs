using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Debloat;

namespace DroidDeviceStudio.Device;

/// <summary>
/// Removing and restoring many packages at once (the debloat page). One call per package, so
/// <see cref="DebloatBatch"/> can count, report progress and carry on after a failure. Built on
/// <see cref="IAppService"/>: the same pm commands as the apps page, in the same command log.
/// </summary>
public interface IDebloatService
{
    /// <summary>
    /// System apps: removed for the user (<c>pm uninstall -k --user</c>), restorable. Where Android refuses that
    /// without root (Android 17+), disabled instead (<see cref="PackageOutcome.Disabled"/>). Apps the user installed
    /// are uninstalled for good.
    /// </summary>
    Task<PackageResult> RemoveAsync(string serial, int userId, AppPackage app, CancellationToken cancellationToken);

    /// <summary>
    /// Brings back a removed system app (<c>pm install-existing</c>) and switches it on again, or switches on an app
    /// that was disabled (by the user, by this page's Android 17 fallback or by another tool).
    /// </summary>
    Task<PackageResult> RestoreAsync(string serial, int userId, AppPackage app, CancellationToken cancellationToken);
}

public sealed class DebloatService(IAppService apps) : IDebloatService
{
    public async Task<PackageResult> RemoveAsync(string serial, int userId, AppPackage app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        try
        {
            await apps.UninstallAsync(serial, userId, app, keepData: false, cancellationToken).ConfigureAwait(false);
            return new PackageResult(app.PackageName, PackageOutcome.Done);
        }
        catch (AppOperationException failure) when (DebloatBatch.IsAlreadyGone(failure))
        {
            return new PackageResult(app.PackageName, PackageOutcome.Skipped);
        }
        catch (AppOperationException failure) when (app.IsSystem && DebloatBatch.IsRemovalBlocked(failure))
        {
            await apps.SetEnabledAsync(serial, userId, app.PackageName, enabled: false, cancellationToken).ConfigureAwait(false);
            return new PackageResult(app.PackageName, PackageOutcome.Disabled);
        }
    }

    public async Task<PackageResult> RestoreAsync(string serial, int userId, AppPackage app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.IsRemoved)
        {
            await apps.RestoreAsync(serial, userId, app.PackageName, cancellationToken).ConfigureAwait(false);

            // Removed while disabled, or disabled by the fallback before: back on, too. It is back either way, so a
            // refusal here doesn't make the restore fail.
            try
            {
                await apps.SetEnabledAsync(serial, userId, app.PackageName, enabled: true, cancellationToken).ConfigureAwait(false);
            }
            catch (AppOperationException)
            {
            }

            return new PackageResult(app.PackageName, PackageOutcome.Done);
        }

        await apps.SetEnabledAsync(serial, userId, app.PackageName, enabled: true, cancellationToken).ConfigureAwait(false);
        return new PackageResult(app.PackageName, PackageOutcome.Done);
    }
}
