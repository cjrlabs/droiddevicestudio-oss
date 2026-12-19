using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Controls;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// "What fills my phone?" on the storage page: measured when the page opens (a few seconds), for the selected device.
/// </summary>
public sealed partial class StorageBreakdownViewModel : ObservableObject, IDisposable
{
    private const int TopFolders = 8;
    private const int TopApps = 10;

    private readonly DevicesViewModel _devices;
    private readonly IStorageBreakdownService _service;
    private readonly ICompanionService _companion;
    private readonly ICommandLog _log;
    private CancellationTokenSource? _run;
    private string? _serial;
    private readonly IStorageCleanupService _cleanup;

    /// <summary>"Make space": filled with every analysis.</summary>
    public StorageCleanupViewModel Cleanup { get; }

    public StorageBreakdownViewModel(DevicesViewModel devices, IStorageBreakdownService service, IStorageCleanupService cleanup, ICompanionService companion, ICommandLog log)
    {
        _cleanup = cleanup;
        Cleanup = new StorageCleanupViewModel(cleanup, ReanalyzeAsync);
        _devices = devices;
        _service = service;
        _companion = companion;
        _log = log;
        devices.PropertyChanged += OnDevicesChanged;
    }

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.Selected) && _devices.Selected?.Serial != _serial)
        {
            _run?.Cancel();
            _serial = _devices.Selected?.Serial;
            _autoStarted = null;
            Result = null;
            Error = null;
            Categories.Clear();
            Folders.Clear();
            Apps.Clear();
            Cleanup.Clear();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStart))]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult), nameof(ShowStart), nameof(CacheText), nameof(HasCache), nameof(AgeNote), nameof(IsStale))]
    public partial StorageBreakdown? Result { get; private set; }

    public bool HasResult => Result is not null;

    /// <summary>The "Show what uses the space" button, until there is a result.</summary>
    public bool ShowStart => Result is null && !IsLoading;

    public ObservableCollection<StorageRowViewModel> Categories { get; } = [];

    public ObservableCollection<StorageRowViewModel> Folders { get; } = [];

    /// <summary>A folder row was clicked: its path below the internal storage ("DCIM", "Android/media").</summary>
    public Action<string>? OpenFolder { get; set; }

    /// <summary>An app row was clicked: its package name.</summary>
    public Action<string>? OpenApp { get; set; }

    public ObservableCollection<StorageRowViewModel> Apps { get; } = [];

    public bool HasCache => Result?.CacheBytes > 100_000_000;

    public string CacheText => Result is { } r ? string.Format(CultureInfo.CurrentCulture, Formats.StorageCache, Formats.Bytes(r.CacheBytes)) : "";

    /// <summary>When Android couldn't re-measure the apps just now.</summary>
    public bool IsStale => Result is { Fresh: false };

    public string AgeNote => IsStale ? Strings.StorageBreakdownStale : Strings.StorageBreakdownFresh;

    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private async Task AnalyzeAsync()
    {
        if (_devices.Selected is not { IsOk: true } device)
        {
            return;
        }

        var serial = device.Serial;
        _run?.Cancel();
        var run = new CancellationTokenSource();
        _run = run;
        IsLoading = true;
        Error = null;
        try
        {
            var analysis = _service.AnalyzeAsync(serial, run.Token);
            var scan = _cleanup.ScanAsync(serial, run.Token);
            var result = await analysis.ConfigureAwait(true);
            var found = await scan.ConfigureAwait(true);
            var labels = await LabelsAsync(serial, run.Token).ConfigureAwait(true);
            if (serial != _devices.Selected?.Serial)
            {
                return;
            }

            Fill(result, labels);
            Result = result;
            Cleanup.Fill(serial, result.Storage.FreeBytes, result.CacheBytes, found);
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.StorageBreakdownFailed, ex, CommandLogText.Format(_log.GetEntries(serial), 10));
        }
        finally
        {
            if (ReferenceEquals(_run, run))
            {
                IsLoading = false;
                _run = null;
            }

            run.Dispose();
        }
    }

    private bool CanAnalyze() => !IsLoading;

    /// <summary>The storage page measures on its own, once per device; after a failure the button retries.</summary>
    internal void AnalyzeIfNeeded()
    {
        if (_devices.Selected is { IsOk: true } device && device.Serial != _autoStarted && Result is null && !IsLoading)
        {
            _autoStarted = device.Serial;
            _ = AnalyzeAsync();
        }
    }

    private string? _autoStarted;

    /// <summary>After a cleanup: measure again, return the free space (null if that failed).</summary>
    private async Task<long?> ReanalyzeAsync()
    {
        await AnalyzeAsync().ConfigureAwait(true);
        return Error is null ? Result?.Storage.FreeBytes : null;
    }

    private async Task<IReadOnlyDictionary<string, string>> LabelsAsync(string serial, CancellationToken token)
    {
        if (!_companion.IsAvailable)
        {
            return new Dictionary<string, string>();
        }

        try
        {
            return (await _companion.GetAppsAsync(serial, null, token).ConfigureAwait(true))
                .GroupBy(a => a.PackageName, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Label, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Dictionary<string, string>(); // package names instead
        }
    }

    private void Fill(StorageBreakdown result, IReadOnlyDictionary<string, string> labels)
    {
        // One scale for everything: the overview is shares of the whole storage, the lists shares of the used part.
        var total = Math.Max(1, result.Storage.TotalBytes);
        var used = Math.Max(1, result.Storage.UsedBytes);
        Categories.Clear();
        foreach (var (category, bytes) in result.Categories.Where(c => c.Value > 0))
        {
            Categories.Add(new StorageRowViewModel(Name(category), Explanation(category), bytes, 100.0 * bytes / total, Slot(category)));
        }

        Categories.Add(new StorageRowViewModel(Strings.StorageCategoryFree, null, result.Storage.FreeBytes, 100.0 * result.Storage.FreeBytes / total, FreeSlot));
        OnPropertyChanged(nameof(BarDescription));

        Folders.Clear();
        foreach (var folder in result.Folders.Where(f => f.Bytes > 0).Take(TopFolders))
        {
            var name = folder.Category == StorageCategory.AppMedia ? Strings.StorageFolderAppMedia : folder.Name;
            var path = folder.Name;
            Folders.Add(new StorageRowViewModel(name, null, folder.Bytes, 100.0 * folder.Bytes / used, Slot(folder.Category), () => OpenFolder?.Invoke(path)) { OpenHint = Strings.StorageOpenFolderHint });
        }

        Apps.Clear();
        foreach (var app in result.Apps.Take(TopApps))
        {
            var detail = string.Format(CultureInfo.CurrentCulture, Formats.StorageAppDetail, Formats.Bytes(app.Size.AppBytes), Formats.Bytes(app.Size.DataBytes));
            var package = app.PackageName;
            Apps.Add(new StorageRowViewModel(labels.GetValueOrDefault(package) ?? package, detail, app.Bytes, 100.0 * app.Bytes / used, Slot(StorageCategory.Apps), () => OpenApp?.Invoke(package)) { OpenHint = Strings.StorageOpenAppHint });
        }
    }

    private const int FreeSlot = 9;

    /// <summary>Each category keeps its color (fixed order, see ChartNColor); "system and other" is neutral.</summary>
    private static int Slot(StorageCategory category) => category switch
    {
        StorageCategory.Apps => 1,
        StorageCategory.PhotosVideos => 2,
        StorageCategory.Audio => 3,
        StorageCategory.Downloads => 4,
        StorageCategory.Documents => 5,
        StorageCategory.AppMedia => 6,
        StorageCategory.OtherFiles => 7,
        _ => 8,
    };

    /// <summary>The bar for screen readers: every part with its size.</summary>
    public string BarDescription => string.Join(", ", Categories.Select(c => c.Tooltip));

    private static string Name(StorageCategory category) => category switch
    {
        StorageCategory.Apps => Strings.StorageCategoryApps,
        StorageCategory.PhotosVideos => Strings.StorageCategoryPhotosVideos,
        StorageCategory.Audio => Strings.StorageCategoryAudio,
        StorageCategory.Downloads => Strings.StorageCategoryDownloads,
        StorageCategory.Documents => Strings.StorageCategoryDocuments,
        StorageCategory.AppMedia => Strings.StorageCategoryAppMedia,
        StorageCategory.OtherFiles => Strings.StorageCategoryOtherFiles,
        _ => Strings.StorageCategorySystem,
    };

    private static string? Explanation(StorageCategory category) => category switch
    {
        StorageCategory.Apps => Strings.StorageCategoryAppsText,
        StorageCategory.AppMedia => Strings.StorageCategoryAppMediaText,
        StorageCategory.OtherFiles => Strings.StorageCategoryOtherFilesText,
        StorageCategory.SystemAndOther => Strings.StorageCategorySystemText,
        _ => null,
    };

    public void Dispose()
    {
        _devices.PropertyChanged -= OnDevicesChanged;
        _run?.Cancel();
    }
}

/// <summary>A part of the storage bar and its legend line, or a line of the app and folder lists.</summary>
/// <param name="open">Folder and app rows: opens the folder on the files page or the app on the apps page.</param>
public sealed class StorageRowViewModel(string name, string? detail, long bytes, double sharePercent, int slot, Action? open = null) : IProportional
{
    public IRelayCommand OpenCommand { get; } = new RelayCommand(() => open?.Invoke(), () => open is not null);

    public string Name { get; } = name;

    public string? Detail { get; } = detail;

    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    public string SizeText { get; } = Formats.Bytes(bytes);

    /// <summary>"12 %", or "&lt; 1 %" for tiny parts.</summary>
    public string ShareText { get; } = sharePercent is > 0 and < 1
        ? Strings.StorageShareBelowOne
        : string.Format(CultureInfo.CurrentCulture, Formats.StorageShare, sharePercent);

    /// <summary>Color of the part (ChartNColor).</summary>
    public int Slot { get; } = slot;

    public double Weight { get; } = bytes;

    public string Tooltip => $"{Name}: {SizeText} ({ShareText})";

    /// <summary>Set for rows that open somewhere: the size line plus where the click leads.</summary>
    public string? OpenHint { get; init; }

    public string OpenTooltip => OpenHint is null ? Tooltip : $"{Tooltip}\n{OpenHint}";
}
