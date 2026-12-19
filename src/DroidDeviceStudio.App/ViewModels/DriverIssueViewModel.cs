using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Drivers;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.App.ViewModels;

public enum DriverInstallState
{
    Idle,
    Downloading,
    Installing,
    Installed,
}

/// <summary>
/// One USB interface without a usable driver. When an installer handles the vendor (Samsung), the card
/// offers to download and install the manufacturer's driver; otherwise it links the driver page.
/// </summary>
public sealed partial class DriverIssueViewModel : ViewModelBase
{
    private readonly IDriverInstaller? _installer;
    private readonly ILogger _logger;

    public DriverIssueViewModel(DriverIssue issue, IDriverInstaller? installer, ILogger logger)
    {
        Issue = issue;
        _installer = installer;
        _logger = logger;
    }

    public DriverIssue Issue { get; }

    public string Title => string.Format(CultureInfo.CurrentCulture, Formats.DriverIssueTitle, Issue.Vendor);

    public string Text => Issue.Problem switch
    {
        DriverProblem.MissingDriver => Strings.DriverMissing,
        DriverProblem.Disabled => Strings.DriverDisabled,
        DriverProblem.NotUsableByAdb => Strings.DriverNotUsable,
        _ => Strings.DriverFailed,
    };

    /// <summary>Technical line for "Show details". The description can be the user's device name: UI only.</summary>
    public string Details => string.Format(CultureInfo.InvariantCulture, "{0} (VID {1:X4}) · {2} · {3} · Code {4}",
        Issue.Vendor, Issue.VendorId, Issue.Description ?? "-", Issue.Problem, Issue.ProblemCode);

    public bool CanInstall => _installer is not null;

    /// <summary>The fix needs no download: Windows' own driver only gets the ADB interface registered.</summary>
    public bool IsRepair => _installer is { DownloadSize: 0 };

    private bool _replug;

    /// <summary>What the button does, before the user presses it: source, size, admin prompt.</summary>
    public string InstallText => _installer is null ? string.Empty
        : IsRepair ? Strings.DriverRepairText
        : string.Format(CultureInfo.CurrentCulture, Formats.DriverInstallText, _installer.DriverName, _installer.DownloadSize / 1_048_576.0);

    public string InstallButtonText => IsRepair ? Strings.DriverRepair : Strings.DriverInstall;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsInstalled), nameof(ShowDownloadProgress), nameof(ShowInstallButton), nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial DriverInstallState State { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool IsBusy => State is DriverInstallState.Downloading or DriverInstallState.Installing;

    public bool IsInstalled => State == DriverInstallState.Installed;

    /// <summary>Real progress while downloading; while the installer runs there is none to show.</summary>
    public bool ShowDownloadProgress => State == DriverInstallState.Downloading;

    public bool ShowInstallButton => CanInstall && State == DriverInstallState.Idle;

    public string StatusText => State switch
    {
        DriverInstallState.Downloading => string.Format(CultureInfo.CurrentCulture, Formats.DriverDownloading, Progress * 100),
        DriverInstallState.Installing => IsRepair ? Strings.DriverRepairing : Strings.DriverInstalling,
        DriverInstallState.Installed => IsRepair ? (_replug ? Strings.DriverRepairedReplug : Strings.DriverRepaired) : Strings.DriverInstalled,
        _ => string.Empty,
    };

    [RelayCommand]
    private void OpenPage() => UrlLauncher.Open(Issue.DriverPage);

    private bool CanStartInstall() => _installer is not null && State == DriverInstallState.Idle;

    [RelayCommand(CanExecute = nameof(CanStartInstall))]
    private async Task InstallAsync()
    {
        if (_installer is null)
        {
            return;
        }

        Error = null;
        Progress = 0;
        State = DriverInstallState.Downloading;
        var progress = new Progress<double>(p =>
        {
            Progress = p;
            if (p >= 1 && State == DriverInstallState.Downloading)
            {
                State = DriverInstallState.Installing;
            }
        });

        try
        {
            var result = await _installer.InstallAsync(Issue, progress, CancellationToken.None).ConfigureAwait(true);
            LogInstallResult(_installer.DriverName, result.Outcome, result.ExitCode);
            switch (result.Outcome)
            {
                case DriverInstallOutcome.Installed:
                    State = DriverInstallState.Installed;
                    break;
                case DriverInstallOutcome.InstalledReplug:
                    _replug = true;
                    State = DriverInstallState.Installed;
                    break;
                case DriverInstallOutcome.Cancelled:
                    State = DriverInstallState.Idle;
                    Error = UserError.Plain(Strings.DriverInstallCancelled);
                    break;
                default:
                    State = DriverInstallState.Idle;
                    Error = UserError.Plain(
                        string.Format(CultureInfo.CurrentCulture, Formats.DriverInstallFailedCode, result.ExitCode),
                        Strings.DriverInstallManualHint);
                    break;
            }
        }
        catch (DriverClockException ex)
        {
            // The file is fine, the PC's clock is not.
            LogInstallError(_installer.DriverName, ex.GetType().Name);
            State = DriverInstallState.Idle;
            Error = UserError.Plain(Strings.DriverCheckClock);
        }
        catch (InvalidDataException ex)
        {
            // Size, hash or signature didn't match: nothing was run.
            LogInstallError(_installer.DriverName, ex.GetType().Name);
            State = DriverInstallState.Idle;
            Error = UserError.From(Strings.DriverDownloadMismatch, ex);
        }
#pragma warning disable CA1031 // Network and file errors end up in the card, never as a crash.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogInstallError(_installer.DriverName, ex.GetType().Name);
            State = DriverInstallState.Idle;
            Error = UserError.From(Strings.DriverInstallFailed, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Driver install {Driver}: {Outcome} (exit code {ExitCode})")]
    private partial void LogInstallResult(string driver, DriverInstallOutcome outcome, int exitCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Driver install {Driver} failed: {Error}")]
    private partial void LogInstallError(string driver, string error);
}
