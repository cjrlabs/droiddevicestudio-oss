using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Capabilities;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>Screenshot quick action: capture, save to Pictures\DroidDevice Studio, show a preview.</summary>
public sealed partial class DeviceItemViewModel
{
    private string? _screenshotPath;

    public bool ShowScreenshotAction => IsOk && Feature(Features.Screenshot).IsEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTakeScreenshot))]
    public partial bool IsTakingScreenshot { get; private set; }

    public bool CanTakeScreenshot => ShowScreenshotAction && !IsTakingScreenshot;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScreenshot))]
    public partial Bitmap? ScreenshotPreview { get; private set; }

    public bool HasScreenshot => ScreenshotPreview is not null;

    [ObservableProperty]
    public partial string? ScreenshotMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScreenshotError))]
    public partial UserError? ScreenshotError { get; private set; }

    public bool HasScreenshotError => ScreenshotError is not null;

    /// <summary>Pictures\DroidDevice Studio: where Windows users look for images first.</summary>
    internal static string ScreenshotFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "DroidDevice Studio");

    [RelayCommand]
    private async Task TakeScreenshotAsync()
    {
        if (!CanTakeScreenshot || !TryGetLifetime(out var token))
        {
            return;
        }

        IsTakingScreenshot = true;
        ScreenshotError = null;
        ScreenshotMessage = Strings.ScreenshotTaking;
        byte[] png;
        try
        {
            png = await _screenshots.CaptureAsync(Serial, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
#pragma warning disable CA1031 // Shown to the user with the technical details.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            IsTakingScreenshot = false;
            ScreenshotMessage = null;
            var error = UserError.From(Strings.ScreenshotFailed, ex, CommandsText);
            ScreenshotError = ex is InvalidDataException ? error with { Hint = Strings.ScreenshotHintNoImage } : error;
            OnPropertyChanged(nameof(CommandsText));
            return;
        }

        try
        {
            var path = UniquePath(ScreenshotFolder, ScreenshotFileName(Title, DateTime.Now));
            Directory.CreateDirectory(ScreenshotFolder);
            await File.WriteAllBytesAsync(path, png, token).ConfigureAwait(true);
            _screenshotPath = path;

            using var stream = new MemoryStream(png);
            var old = ScreenshotPreview;
            ScreenshotPreview = Bitmap.DecodeToHeight(stream, 720);
            old?.Dispose();
            ScreenshotMessage = string.Format(CultureInfo.CurrentCulture, Formats.ScreenshotSaved, Path.GetFileName(path));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ScreenshotMessage = null;
            ScreenshotError = UserError.From(Strings.ScreenshotSaveFailed, ex);
        }
        finally
        {
            IsTakingScreenshot = false;
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    [RelayCommand]
    private void OpenScreenshot()
    {
        if (_screenshotPath is { } path && File.Exists(path))
        {
            UrlLauncher.Open(path);
        }
    }

    [RelayCommand]
    private void ShowScreenshotInFolder()
    {
        if (_screenshotPath is { } path && File.Exists(path))
        {
            UrlLauncher.ShowInFolder(path);
        }
    }

    [RelayCommand]
    private void CloseScreenshot()
    {
        var old = ScreenshotPreview;
        ScreenshotPreview = null;
        ScreenshotMessage = null;
        old?.Dispose();
    }

    /// <summary>"Galaxy Z Flip4 2026-12-03 14-05-09.png": sorts by time, readable, valid on Windows.</summary>
    internal static string ScreenshotFileName(string deviceName, DateTime time) => CaptureFileName(deviceName, time, ".png");

    /// <summary>Device name and time, for screenshots and recordings.</summary>
    internal static string CaptureFileName(string deviceName, DateTime time, string extension)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. deviceName.Select(c => invalid.Contains(c) ? '_' : c)]).Trim().TrimEnd('.');
        return $"{(name.Length > 0 ? name : "Android")} {time.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture)}{extension}";
    }

    /// <summary>Two screenshots in the same second get " (2)", " (3)" …</summary>
    private static string UniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(fileName)} ({n.ToString(CultureInfo.InvariantCulture)}){Path.GetExtension(fileName)}");
        }

        return path;
    }
}
