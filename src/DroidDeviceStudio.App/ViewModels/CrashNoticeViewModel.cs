using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Privacy;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Card on the start page after this app crashed: look at the report, send it by e-mail, or discard it. Nothing is
/// sent by itself.
/// </summary>
public sealed partial class CrashNoticeViewModel : ViewModelBase
{
    private readonly string? _report = CrashReportStore.Read();

    public CrashNoticeViewModel()
    {
        IsVisible = _report is not null;
    }

    [ObservableProperty]
    public partial bool IsVisible { get; private set; }

    /// <summary>Opens the report in the text editor; from there it can also be attached to the mail.</summary>
    [RelayCommand]
    private static void View() => UrlLauncher.Open(CrashReportStore.FilePath);

    [RelayCommand]
    private void Send()
    {
        if (_report is null)
        {
            return;
        }

        var version = typeof(CrashNoticeViewModel).Assembly.GetName().Version?.ToString(3) ?? "?";
        var subject = string.Format(CultureInfo.CurrentCulture, Formats.CrashMailSubject, version);
        var body = Strings.CrashMailIntro + "\n\n\n" + _report;
        UrlLauncher.Open(AppCrashReports.MailtoLink(AppCrashReports.MailAddress, subject, body, Strings.CrashMailShortened));
        CrashReportStore.Delete();
        IsVisible = false;
    }

    [RelayCommand]
    private void Discard()
    {
        CrashReportStore.Delete();
        IsVisible = false;
    }
}
