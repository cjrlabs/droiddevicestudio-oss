using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

public enum CleanupAction
{
    None,
    Caches,
    Thumbnails,
    Files,
}

/// <summary>
/// "Make space", below the storage breakdown: app caches, thumbnails, installation files and large files. Every
/// action is confirmed on the page first and says what it does; afterwards the storage is measured again.
/// </summary>
public sealed partial class StorageCleanupViewModel : ObservableObject
{
    /// <summary>Below this a suggestion isn't worth a line.</summary>
    private const long WorthIt = 10_000_000;

    private readonly IStorageCleanupService _service;
    private readonly Func<Task<long?>> _reanalyze;
    private string? _serial;
    private long _cacheBytes;
    private long _freeBytes;
    private IReadOnlyList<ThumbnailFolder> _thumbnails = [];

    /// <param name="reanalyze">Measures the storage again; returns the free bytes afterwards (null if that failed).</param>
    public StorageCleanupViewModel(IStorageCleanupService service, Func<Task<long?>> reanalyze)
    {
        _service = service;
        _reanalyze = reanalyze;
    }

    internal void Clear()
    {
        _serial = null;
        _cacheBytes = 0;
        _thumbnails = [];
        Unhook();
        Apks.Clear();
        LargeFiles.Clear();
        Pending = CleanupAction.None;
        ResultText = null;
        Error = null;
        Refresh();
    }

    internal void Fill(string serial, long freeBytes, long cacheBytes, CleanupScan scan)
    {
        _serial = serial;
        _freeBytes = freeBytes;
        _cacheBytes = cacheBytes;
        _thumbnails = scan.Thumbnails;
        Unhook();
        Apks.Clear();
        LargeFiles.Clear();
        foreach (var file in scan.Apks)
        {
            Apks.Add(Hook(new CleanupFileViewModel(file)));
        }

        foreach (var file in scan.LargeFiles)
        {
            LargeFiles.Add(Hook(new CleanupFileViewModel(file)));
        }

        Pending = CleanupAction.None;
        Refresh();
    }

    private CleanupFileViewModel Hook(CleanupFileViewModel file)
    {
        file.PropertyChanged += OnFileChanged;
        return file;
    }

    private void Unhook()
    {
        foreach (var file in Apks.Concat(LargeFiles))
        {
            file.PropertyChanged -= OnFileChanged;
        }
    }

    private void OnFileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanupFileViewModel.IsSelected))
        {
            if (Pending == CleanupAction.Files)
            {
                Pending = CleanupAction.None; // the confirmation was for another selection
            }

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectionText));
            DeleteSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    private void Refresh()
    {
        OnPropertyChanged(string.Empty);
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    // ---- What's there ----

    public bool HasAnything => HasCaches || HasThumbnails || HasApks || HasLargeFiles;

    public bool HasCaches => _cacheBytes >= WorthIt;

    public string CachesText => string.Format(CultureInfo.CurrentCulture, Formats.CleanupCaches, Formats.Bytes(_cacheBytes));

    public bool HasThumbnails => _thumbnails.Sum(t => t.Bytes) >= WorthIt;

    public string ThumbnailsText => string.Format(CultureInfo.CurrentCulture, Formats.CleanupThumbnails, Formats.Bytes(_thumbnails.Sum(t => t.Bytes)));

    public ObservableCollection<CleanupFileViewModel> Apks { get; } = [];

    public bool HasApks => Apks.Count > 0;

    public ObservableCollection<CleanupFileViewModel> LargeFiles { get; } = [];

    public bool HasLargeFiles => LargeFiles.Count > 0;

    private List<CleanupFileViewModel> Selected => [.. Apks.Concat(LargeFiles).Where(f => f.IsSelected)];

    public bool HasSelection => Selected.Count > 0;

    public string SelectionText
    {
        get
        {
            var selected = Selected;
            return string.Format(CultureInfo.CurrentCulture, Formats.CleanupSelection, selected.Count, Formats.Bytes(selected.Sum(f => f.Bytes)));
        }
    }

    // ---- Confirm, then act ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirming), nameof(ConfirmText), nameof(ConfirmButton))]
    public partial CleanupAction Pending { get; private set; }

    public bool IsConfirming => Pending != CleanupAction.None;

    public string ConfirmText => Pending switch
    {
        CleanupAction.Caches => Strings.CleanupConfirmCaches,
        CleanupAction.Thumbnails => Strings.CleanupConfirmThumbnails,
        CleanupAction.Files => string.Format(CultureInfo.CurrentCulture, Formats.CleanupConfirmFiles, Selected.Count, Formats.Bytes(Selected.Sum(f => f.Bytes))),
        _ => "",
    };

    public string ConfirmButton => Pending == CleanupAction.Caches ? Strings.CleanupClearCaches : Strings.CleanupDelete;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsWorking { get; private set; }

    public bool IsIdle => !IsWorking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial string? ResultText { get; private set; }

    public bool HasResult => ResultText is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [RelayCommand]
    private void AskCaches() => Ask(CleanupAction.Caches);

    [RelayCommand]
    private void AskThumbnails() => Ask(CleanupAction.Thumbnails);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void DeleteSelected() => Ask(CleanupAction.Files);

    private void Ask(CleanupAction action)
    {
        ResultText = null;
        Error = null;
        Pending = action;
    }

    [RelayCommand]
    private void Cancel() => Pending = CleanupAction.None;

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (_serial is not { } serial || Pending == CleanupAction.None)
        {
            return;
        }

        var action = Pending;
        var paths = action switch
        {
            CleanupAction.Thumbnails => _thumbnails.Select(t => t.Path).ToList(),
            CleanupAction.Files => Selected.Select(f => f.Path).ToList(),
            _ => [],
        };
        Pending = CleanupAction.None;
        IsWorking = true;
        Error = null;
        ResultText = null;
        try
        {
            var freeBefore = _freeBytes;
            if (action == CleanupAction.Caches)
            {
                await _service.TrimCachesAsync(serial, CancellationToken.None).ConfigureAwait(true);
            }
            else
            {
                await _service.DeleteAsync(serial, paths, CancellationToken.None).ConfigureAwait(true);
            }

            var freeAfter = await _reanalyze().ConfigureAwait(true);
            ResultText = freeAfter is { } a && a > freeBefore
                ? string.Format(CultureInfo.CurrentCulture, Formats.CleanupFreed, Formats.Bytes(a - freeBefore))
                : Strings.CleanupDone;
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(action == CleanupAction.Caches ? Strings.CleanupCachesFailed : Strings.CleanupDeleteFailed, ex);
        }
        finally
        {
            IsWorking = false;
        }
    }
}

public sealed partial class CleanupFileViewModel(CleanupFile file) : ObservableObject
{
    public string Path => file.Path;

    public long Bytes => file.Bytes;

    public string Name => file.Name;

    /// <summary>"Download · 12.11.2026".</summary>
    public string Detail { get; } = $"{file.Folder} · {file.Modified.LocalDateTime.ToString("d", CultureInfo.CurrentCulture)}";

    public string SizeText { get; } = Formats.Bytes(file.Bytes);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
