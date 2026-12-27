using DroidDeviceStudio.Core.Apps;

namespace DroidDeviceStudio.Core.Debloat;

public enum PackageOutcome
{
    /// <summary>Removed or restored.</summary>
    Done,

    /// <summary>
    /// Android 17+ refuses to remove system apps for one user without root. The app was disabled instead
    /// (<c>pm disable-user</c>): still installed, but hidden and never started.
    /// </summary>
    Disabled,

    /// <summary>Nothing to do: the package isn't on the device anymore.</summary>
    Skipped,

    Failed,
}

/// <param name="Package">Package name.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Error">For <see cref="PackageOutcome.Failed"/>: what went wrong (pm's answer or the exception).</param>
public sealed record PackageResult(string Package, PackageOutcome Outcome, Exception? Error = null);

public sealed record BatchSummary(int Done, int Disabled, int Skipped, int Failed, bool Cancelled);

/// <summary>
/// Runs one operation (remove, restore) package by package, so one failure never stops the rest and progress is
/// visible.
/// </summary>
public static class DebloatBatch
{
    /// <param name="packages">Packages to process.</param>
    /// <param name="operation">The device call for one package.</param>
    /// <param name="progress">Called after every package.</param>
    /// <param name="cancellationToken">Stops after the package that is running.</param>
    public static async Task<BatchSummary> RunAsync(IReadOnlyList<string> packages,
        Func<string, CancellationToken, Task<PackageResult>> operation, IProgress<PackageResult>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(operation);

        int done = 0, disabled = 0, skipped = 0, failed = 0;
        foreach (var package in packages)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new BatchSummary(done, disabled, skipped, failed, Cancelled: true);
            }

            PackageResult result;
            try
            {
                result = await operation(package, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new BatchSummary(done, disabled, skipped, failed, Cancelled: true);
            }
#pragma warning disable CA1031 // One package failing (device error, timeout) must not stop the others; the result carries it.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                result = new PackageResult(package, PackageOutcome.Failed, ex);
            }

            switch (result.Outcome)
            {
                case PackageOutcome.Done:
                    done++;
                    break;
                case PackageOutcome.Disabled:
                    disabled++;
                    break;
                case PackageOutcome.Skipped:
                    skipped++;
                    break;
                default:
                    failed++;
                    break;
            }

            progress?.Report(result);
        }

        return new BatchSummary(done, disabled, skipped, failed, Cancelled: false);
    }

    /// <summary>
    /// Android 17+ answers <c>pm uninstall --user</c> on a system app with "only root can delete system app for a
    /// particular user". Disabling still works and is the closest thing.
    /// </summary>
    public static bool IsRemovalBlocked(AppOperationException failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return Contains(failure.FailureCode, "only root can delete system app") || Contains(failure.Message, "only root can delete system app");
    }

    /// <summary>
    /// The package isn't there for this user anymore: "not installed for 0" or "Unknown package". The goal is
    /// reached, so it is skipped rather than failed. Not DELETE_FAILED_INTERNAL_ERROR: older Android also says that for
    /// protected apps, and the page only offers packages it just saw installed.
    /// </summary>
    public static bool IsAlreadyGone(AppOperationException failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return Contains(failure.FailureCode, "not installed for") || Contains(failure.Message, "not installed for")
            || Contains(failure.Message, "Unknown package");
    }

    private static bool Contains(string? text, string value) => text?.Contains(value, StringComparison.OrdinalIgnoreCase) == true;
}
