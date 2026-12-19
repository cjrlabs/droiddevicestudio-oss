using System.Reflection;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Companion;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Device;

/// <summary>The erase helper APK this build ships with (companion/wipe, built by build/build-companion.ps1), if any.</summary>
public interface IWipeHelperPackage
{
    bool IsAvailable { get; }

    Stream Open();
}

public sealed class EmbeddedWipeHelperPackage(Assembly assembly) : IWipeHelperPackage
{
    public const string ApkResource = "DroidDeviceStudio.Wipe.apk";

    public bool IsAvailable => assembly.GetManifestResourceInfo(ApkResource) is not null;

    public Stream Open() => assembly.GetManifestResourceStream(ApkResource) ?? throw new InvalidOperationException("No erase helper in this build.");
}

/// <summary>
/// Factory reset from the PC. Plain adb can't do it: a small helper app (targetSdk 33, because Android 14+ refuses
/// the reset to plain admins of newer apps) is installed, made device admin and asked to erase the phone. Where
/// Android refuses anyway, the helper is removed again and the PC opens the reset in the phone's settings, where the
/// user confirms.
/// </summary>
public interface IDeviceWipeService
{
    /// <summary>Accounts that will be asked for after the reset (FRP, Samsung reactivation lock).</summary>
    Task<WipeCheck> CheckAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Erases the phone. On <see cref="WipeOutcome.Started"/> it restarts and adb loses it.</summary>
    Task<WipeOutcome> WipeAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Opens the settings page closest to the reset (the reset screen itself is closed to adb).</summary>
    Task<ResetScreen> OpenResetSettingsAsync(string serial, CancellationToken cancellationToken);
}

public sealed class DeviceWipeService(IAdbShell shell, IAppTransfer transfer, IWipeHelperPackage helper) : IDeviceWipeService
{
    private const string Helper = CompanionParsers.WipePackageName;
    private const string Admin = Helper + "/.WipeAdminReceiver";

    /// <summary>
    /// The reset screen itself needs MASTER_CLEAR (system only, adb gets "Permission Denial"), so the PC opens the
    /// page before it: Samsung's "Reset" list, or "System" (Pixel and others), where "Reset options" is one tap away.
    /// </summary>
    private static readonly (string Activity, ResetScreen Screen)[] ResetScreens =
    [
        ("com.android.settings/.Settings$ResetDashboardFragmentActivity", ResetScreen.ResetList),
        ("com.android.settings/.Settings$SystemDashboardActivity", ResetScreen.System),
    ];

    public async Task<WipeCheck> CheckAsync(string serial, CancellationToken cancellationToken)
    {
        var result = await shell.RunAsync(serial, SecurityParsers.AccountsCommand, cancellationToken).ConfigureAwait(false);
        var (google, samsung) = SecurityParsers.ParseAccounts(result.Output);
        return new WipeCheck(google, samsung);
    }

    public async Task<WipeOutcome> WipeAsync(string serial, CancellationToken cancellationToken)
    {
        if (!helper.IsAvailable)
        {
            return WipeOutcome.NotAllowed;
        }

        await InstallHelperAsync(serial, cancellationToken).ConfigureAwait(false);
        var activate = await shell.RunAsync(serial, $"dpm set-active-admin --user current {Admin} 2>&1", cancellationToken).ConfigureAwait(false);
        if (!activate.Output.Contains("Success", StringComparison.Ordinal)
            && !activate.Output.Contains("already", StringComparison.OrdinalIgnoreCase))
        {
            await RemoveHelperAsync(serial).ConfigureAwait(false);
            return WipeOutcome.NotAllowed;
        }

        WipeOutcome outcome;
        try
        {
            // No cancellation from here on: half a wipe call must not leave the admin behind.
            var answer = await shell.RunAsync(serial, CompanionParsers.CallCommand("wipe", "erase-everything", Helper), CancellationToken.None, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            outcome = CompanionParsers.ParseWipe(answer.Output);
        }
#pragma warning disable CA1031 // The phone dropping off mid-call is what a starting reset looks like.
        catch (Exception)
#pragma warning restore CA1031
        {
            outcome = WipeOutcome.Started;
        }

        if (outcome != WipeOutcome.Started)
        {
            await RemoveHelperAsync(serial).ConfigureAwait(false);
        }

        return outcome;
    }

    private async Task InstallHelperAsync(string serial, CancellationToken cancellationToken)
    {
        // A leftover from an earlier attempt (maybe still admin, maybe another key): start clean.
        await RemoveHelperAsync(serial).ConfigureAwait(false);
        var temp = Path.Combine(Path.GetTempPath(), $"dds-wipe-{Guid.NewGuid():N}.apk");
        try
        {
            await using (var source = helper.Open())
            await using (var target = File.Create(temp))
            {
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }

            await transfer.InstallAsync(serial, [temp], null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Gives up the admin role (an active admin can't be uninstalled) and uninstalls the helper.</summary>
    private Task<ShellResult> RemoveHelperAsync(string serial)
        => shell.RunAsync(serial,
            $"{CompanionParsers.CallCommand("admin/remove", null, Helper)} >/dev/null 2>&1; dpm remove-active-admin --user current {Admin} >/dev/null 2>&1; pm uninstall {Helper} >/dev/null 2>&1; true",
            CancellationToken.None);

    public async Task<ResetScreen> OpenResetSettingsAsync(string serial, CancellationToken cancellationToken)
    {
        foreach (var (activity, screen) in ResetScreens)
        {
            var result = await shell.RunAsync(serial, $"am start -n '{activity}' 2>&1", cancellationToken).ConfigureAwait(false);
            if (!result.Output.Contains("Error", StringComparison.Ordinal) && !result.Output.Contains("Exception", StringComparison.Ordinal))
            {
                return screen;
            }
        }

        await shell.RunAsync(serial, "am start -a android.settings.SETTINGS", cancellationToken).ConfigureAwait(false);
        return ResetScreen.Settings;
    }
}
