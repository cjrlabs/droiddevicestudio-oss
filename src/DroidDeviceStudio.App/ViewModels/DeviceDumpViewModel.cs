using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Expert mode: the "Device details" tab of the diagnostics page. Every property, setting and feature the shell can
/// read, searchable and exportable. Personal values (serial number, Android ID …) are hidden by default, on screen
/// and in the export alike.
/// </summary>
public sealed partial class DeviceDumpViewModel : ObservableObject, IDisposable
{
    private readonly IDeviceDumpService _service;
    private readonly ICommandLog _log;
    private CancellationTokenSource? _load;
    private IReadOnlyList<DumpEntry> _all = [];
    private bool _active;
    private string? _loadedSerial;

    public DeviceDumpViewModel(IDeviceDumpService service, ICommandLog log)
    {
        _service = service;
        _log = log;
        Sections = [new DumpSectionChoice(null, Strings.DumpSectionAll), .. Enum.GetValues<DumpSection>().Select(s => new DumpSectionChoice(s, SectionName(s)))];
        SelectedSection = Sections[0];
    }

    public string? Serial { get; private set; }

    private string? _deviceTitle;
    private string? _androidVersion;

    public void SetDevice(DeviceItemViewModel? device)
    {
        _deviceTitle = device?.Title;
        _androidVersion = device?.Snapshot.AndroidVersion;
        if (device?.Serial == Serial)
        {
            return;
        }

        Serial = device?.Serial;
        _load?.Cancel();
        _loadedSerial = null;
        _all = [];
        Error = null;
        ApplyFilter();
        LoadIfNeeded();
    }

    /// <summary>Reads the device only when the tab is shown.</summary>
    public void SetActive(bool active)
    {
        _active = active;
        LoadIfNeeded();
    }

    private void LoadIfNeeded()
    {
        if (_active && Serial is not null && _loadedSerial != Serial && !IsLoading)
        {
            _ = LoadAsync();
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public IReadOnlyList<DumpSectionChoice> Sections { get; }

    [ObservableProperty]
    public partial DumpSectionChoice SelectedSection { get; set; }

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    /// <summary>On by default: what's shown is what gets exported.</summary>
    [ObservableProperty]
    public partial bool HidePersonal { get; set; } = true;

    partial void OnSelectedSectionChanged(DumpSectionChoice value) => ApplyFilter();

    partial void OnSearchTextChanged(string? value) => ApplyFilter();

    partial void OnHidePersonalChanged(bool value) => ApplyFilter();

    public ObservableCollection<DumpRowViewModel> Visible { get; } = [];

    public bool HasEntries => _all.Count > 0;

    public string CountText => string.Format(CultureInfo.CurrentCulture, Formats.DumpCount, Visible.Count, _all.Count);

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() => LoadAsync();

    private bool CanRefresh() => !IsLoading && Serial is not null;

    private async Task LoadAsync()
    {
        if (Serial is not { } serial)
        {
            return;
        }

        _load?.Cancel();
        var load = new CancellationTokenSource();
        _load = load;
        IsLoading = true;
        Error = null;
        try
        {
            var entries = await _service.GetDumpAsync(serial, load.Token).ConfigureAwait(true);
            if (serial == Serial)
            {
                _all = entries;
                _loadedSerial = serial;
                ApplyFilter();
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.DumpFailed, ex, CommandLogText.Format(_log.GetEntries(serial), 5));
        }
        finally
        {
            if (ReferenceEquals(_load, load))
            {
                IsLoading = false;
                _load = null;
            }

            load.Dispose();
        }
    }

    private IEnumerable<DumpEntry> Filtered()
    {
        var section = SelectedSection.Section;
        var search = SearchText?.Trim();
        return _all.Where(e => (section is null || e.Section == section)
            && (string.IsNullOrEmpty(search)
                || e.Key.Contains(search, StringComparison.OrdinalIgnoreCase)
                || ((!HidePersonal || !e.IsPersonal) && e.Value.Contains(search, StringComparison.OrdinalIgnoreCase))));
    }

    private void ApplyFilter()
    {
        Visible.Clear();
        var showSection = SelectedSection.Section is null;
        foreach (var entry in Filtered())
        {
            Visible.Add(new DumpRowViewModel(entry, HidePersonal && entry.IsPersonal, showSection ? SectionName(entry.Section) : null));
        }

        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>"Device details Pixel 7 2026-12-03" (the view adds .html or .txt).</summary>
    public string SuggestedFileName
    {
        get
        {
            var invalid = Path.GetInvalidFileNameChars();
            var device = new string([.. (_deviceTitle ?? "Android").Select(c => invalid.Contains(c) ? '_' : c)]).Trim();
            return $"{Strings.DumpFileName} {device} {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        }
    }

    /// <summary>The filtered entries (what's on screen), with personal values hidden if the switch is on; a web page for .html, else text.</summary>
    internal async Task ExportAsync(string path)
    {
        var device = (_deviceTitle ?? "Android") + (_androidVersion is null ? "" : $" · Android {_androidVersion}");
        var note = HidePersonal ? Strings.DumpExportHiddenNote : Strings.DumpExportPersonalNote;
        var when = DateTime.Now.ToString("g", CultureInfo.CurrentCulture);
        var html = string.Equals(Path.GetExtension(path), ".html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetExtension(path), ".htm", StringComparison.OrdinalIgnoreCase);
        var text = html
            ? DeviceDumpParsers.ExportHtml(Filtered(), $"{Strings.DumpTitle} – {_deviceTitle ?? "Android"}", [device, when, note], SectionName, HidePersonal,
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)
            : DeviceDumpParsers.Export(Filtered(), [$"{Strings.DumpTitle}: {device}", when, note], SectionName, HidePersonal);
        try
        {
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(false)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = UserError.From(Strings.DumpExportFailed, ex);
        }
    }

    /// <summary>For Ctrl+C: the chosen rows as "key = value", in list order.</summary>
    internal string CopyText(IEnumerable<DumpRowViewModel> rows)
    {
        var chosen = rows.ToHashSet();
        return string.Join(Environment.NewLine, Visible.Where(chosen.Contains).Select(r => r.Value.Length > 0 ? $"{r.Key} = {r.Value}" : r.Key));
    }

    public static string SectionName(DumpSection section) => section switch
    {
        DumpSection.Properties => Strings.DumpSectionProperties,
        DumpSection.SystemSettings => Strings.DumpSectionSystemSettings,
        DumpSection.SecureSettings => Strings.DumpSectionSecureSettings,
        DumpSection.GlobalSettings => Strings.DumpSectionGlobalSettings,
        DumpSection.Features => Strings.DumpSectionFeatures,
        DumpSection.Libraries => Strings.DumpSectionLibraries,
        DumpSection.Cpu => Strings.DumpSectionCpu,
        DumpSection.Memory => Strings.DumpSectionMemory,
        DumpSection.Kernel => Strings.DumpSectionKernel,
        _ => Strings.DumpSectionDisplay,
    };

    public void Dispose() => _load?.Cancel();
}

/// <param name="Section">Null shows all sections.</param>
public sealed record DumpSectionChoice(DumpSection? Section, string Label);

public sealed class DumpRowViewModel(DumpEntry entry, bool hidden, string? section)
{
    public string Key { get; } = entry.Key;

    public string Value { get; } = hidden ? DeviceDumpParsers.Hidden : entry.Value;

    public bool IsHidden { get; } = hidden;

    /// <summary>Only in the "all" view.</summary>
    public string? Section { get; } = section;

    public bool HasSection => Section is not null;

    public string AccessibleName => $"{Key}: {Value}";
}
