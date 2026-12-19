using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.Files;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>One folder or file of the mirror (folders sum up what's below them).</summary>
public sealed class BrowserEntryViewModel
{
    internal BrowserEntryViewModel(string name, string devicePath, bool isFolder, IReadOnlyList<MirroredFile> files, string? location = null)
    {
        Name = name;
        DevicePath = devicePath;
        IsFolder = isFolder;
        Files = files;
        Location = location;
    }

    public string Name { get; }

    internal string DevicePath { get; }

    public bool IsFolder { get; }

    /// <summary>The file itself, or every file below the folder.</summary>
    internal IReadOnlyList<MirroredFile> Files { get; }

    /// <summary>Search results only: the folder the file is in.</summary>
    public string? Location { get; }

    public bool HasLocation => Location is not null;

    public string Icon => IsFolder ? "📁" : "📄";

    public string SizeText => Formats.Bytes(Files.Sum(f => f.Size));

    public string DetailText => IsFolder
        ? string.Format(CultureInfo.CurrentCulture, Formats.BrowserFolderFiles, Files.Count)
        : DateTimeOffset.FromUnixTimeMilliseconds(Files[0].ModifiedUnixMs).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public override string ToString() => Name;
}

public sealed record BrowserCrumbViewModel(string Name, string? DevicePath);

public sealed partial class BackupBrowserViewModel
{
    private const int MaxSearchResults = 500;

    private IReadOnlyList<BrowserEntryViewModel> _selection = [];

    /// <summary>Null: the list of storages (internal, SD cards).</summary>
    private string? _current;

    public ObservableCollection<BrowserEntryViewModel> Entries { get; } = [];

    public ObservableCollection<BrowserCrumbViewModel> Crumbs { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching))]
    public partial string? SearchText { get; set; }

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    [ObservableProperty]
    public partial string? FilesInfo { get; private set; }

    public bool HasNoFiles => _folder is { Manifest.Files.Count: 0 };

    partial void OnSearchTextChanged(string? value) => Rebuild();

    [RelayCommand]
    private void OpenCrumb(BrowserCrumbViewModel crumb) => OpenFolder(crumb.DevicePath);

    internal void OpenEntry(BrowserEntryViewModel entry)
    {
        if (entry.IsFolder)
        {
            OpenFolder(entry.DevicePath);
        }
        else
        {
            _selection = [entry];
            OpenSelectedCommand.Execute(null);
        }
    }

    internal void SetSelection(IReadOnlyList<BrowserEntryViewModel> selection)
    {
        _selection = selection;
        OpenSelectedCommand.NotifyCanExecuteChanged();
        RestoreSelectedCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
    }

    public bool HasSelection => _selection.Count > 0;

    public string SelectionText => _selection.Count == 0 ? "" : string.Format(CultureInfo.CurrentCulture, Formats.BrowserSelection,
        _selection.Sum(e => e.Files.Count), Formats.Bytes(_selection.Sum(e => e.Files.Sum(f => f.Size))));

    private void OpenFolder(string? devicePath)
    {
        _current = devicePath;
        if (SearchText is not null)
        {
            SearchText = null; // rebuilds
        }
        else
        {
            Rebuild();
        }

        Crumbs.Clear();
        Crumbs.Add(new BrowserCrumbViewModel(Strings.BrowserAllStorage, null));
        if (devicePath is null)
        {
            return;
        }

        var root = MirrorPlanner.RootOf(devicePath + "/x");
        Crumbs.Add(new BrowserCrumbViewModel(RootName(root), root));
        var path = root;
        foreach (var part in devicePath[root.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path += "/" + part;
            Crumbs.Add(new BrowserCrumbViewModel(part, path));
        }
    }

    private static string RootName(string root) => root == MirrorPlanner.StorageRoot
        ? Strings.BrowserInternalStorage
        : string.Format(CultureInfo.CurrentCulture, Formats.BrowserSdCard, root["/storage/".Length..]);

    private void Rebuild()
    {
        Entries.Clear();
        SetSelection([]);
        OnPropertyChanged(nameof(HasNoFiles));
        if (_folder is not { } folder)
        {
            return;
        }

        var files = folder.Manifest.Files;
        if (IsSearching)
        {
            var query = SearchText!.Trim();
            var hits = files.Where(f => FileName(f.DevicePath).Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(f => FileName(f.DevicePath), StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            foreach (var f in hits.Take(MaxSearchResults))
            {
                var parent = f.DevicePath[..f.DevicePath.LastIndexOf('/')];
                var root = MirrorPlanner.RootOf(f.DevicePath);
                var location = RootName(root) + parent[root.Length..];
                Entries.Add(new BrowserEntryViewModel(FileName(f.DevicePath), f.DevicePath, false, [f], location));
            }

            FilesInfo = hits.Count > MaxSearchResults
                ? string.Format(CultureInfo.CurrentCulture, Formats.BrowserSearchMore, MaxSearchResults, hits.Count)
                : string.Format(CultureInfo.CurrentCulture, Formats.BrowserSearchHits, hits.Count);
            return;
        }

        if (_current is null)
        {
            foreach (var group in files.GroupBy(f => MirrorPlanner.RootOf(f.DevicePath)).OrderBy(g => g.Key == MirrorPlanner.StorageRoot ? 0 : 1))
            {
                Entries.Add(new BrowserEntryViewModel(RootName(group.Key), group.Key, true, [.. group]));
            }

            FilesInfo = null;
            return;
        }

        var prefix = _current + "/";
        var below = files.Where(f => f.DevicePath.StartsWith(prefix, StringComparison.Ordinal));
        var folders = new SortedDictionary<string, List<MirroredFile>>(StringComparer.CurrentCultureIgnoreCase);
        var plain = new List<MirroredFile>();
        foreach (var f in below)
        {
            var rest = f.DevicePath[prefix.Length..];
            var slash = rest.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0)
            {
                plain.Add(f);
            }
            else
            {
                var name = rest[..slash];
                if (!folders.TryGetValue(name, out var list))
                {
                    folders[name] = list = [];
                }

                list.Add(f);
            }
        }

        foreach (var (name, list) in folders)
        {
            Entries.Add(new BrowserEntryViewModel(name, prefix + name, true, list));
        }

        foreach (var f in plain.OrderBy(f => FileName(f.DevicePath), StringComparer.CurrentCultureIgnoreCase))
        {
            Entries.Add(new BrowserEntryViewModel(FileName(f.DevicePath), f.DevicePath, false, [f]));
        }

        FilesInfo = null;
    }

    private static string FileName(string devicePath) => devicePath[(devicePath.LastIndexOf('/') + 1)..];

    private string LocalFile(MirroredFile file) => Path.Combine(_folder!.Path, file.LocalPath);

    // ---- On the PC ----

    private bool CanOpenSelected() => IsIdle && _selection is [{ IsFolder: false }];

    /// <summary>A copy is opened, so an app that changes the file never changes the backup.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenSelected))]
    private async Task OpenSelectedAsync()
    {
        if (_selection is not [{ IsFolder: false } entry])
        {
            return;
        }

        if (!OpenCopies.IsSafeToOpen(entry.Name))
        {
            Error = UserError.Plain(string.Format(CultureInfo.CurrentCulture, Formats.FilesOpenBlocked, entry.Name));
            return;
        }

        var source = LocalFile(entry.Files[0]);
        await RunAsync(async token =>
        {
            var target = Path.Combine(OpenCopies.NewFolder(), entry.Name);
            await Task.Run(() => File.Copy(source, target), token).ConfigureAwait(true);
            UrlLauncher.Open(target);
        }, Strings.BrowserOpenFailed).ConfigureAwait(true);
    }

    [RelayCommand]
    private void ShowInExplorer()
    {
        if (_selection is [{ IsFolder: false } file])
        {
            UrlLauncher.ShowInFolder(LocalFile(file.Files[0]));
        }
        else if (_selection is [{ IsFolder: true } folder] && folder.Files.Count > 0)
        {
            // The folder on the PC: the common part of the files' paths below it.
            var local = LocalFile(folder.Files[0]);
            var depth = folder.Files[0].DevicePath[folder.DevicePath.Length..].Count(c => c == '/');
            for (var i = 0; i < depth; i++)
            {
                local = Path.GetDirectoryName(local)!;
            }

            UrlLauncher.Open(local);
        }
    }

    /// <summary>Copies the selection into <paramref name="target"/>; folders keep their structure, nothing is overwritten.</summary>
    internal async Task CopyToAsync(string target)
    {
        var selection = _selection;
        if (selection.Count == 0)
        {
            return;
        }

        await RunAsync(async token =>
        {
            var jobs = selection.SelectMany(e => e.Files.Select(f => (Source: LocalFile(f), Relative: RelativeName(e, f)))).ToList();
            var copied = 0;
            await Task.Run(() =>
            {
                foreach (var (source, relative) in jobs)
                {
                    token.ThrowIfCancellationRequested();
                    var destination = FreeName(Path.Combine(target, relative));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(source, destination);
                    copied++;
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => ProgressText = string.Format(CultureInfo.CurrentCulture, Formats.BrowserCopyProgress, copied, jobs.Count));
                }
            }, token).ConfigureAwait(true);
            Message = string.Format(CultureInfo.CurrentCulture, Formats.BrowserCopied, copied);
        }, Strings.BrowserCopyFailed).ConfigureAwait(true);
    }

    /// <summary>The file's name, below the chosen folder's name for folders (Windows-safe, as in the mirror).</summary>
    private static string RelativeName(BrowserEntryViewModel entry, MirroredFile file)
    {
        if (!entry.IsFolder)
        {
            return RemoteFiles.ToWindowsName(entry.Name);
        }

        var below = file.DevicePath[(entry.DevicePath.Length + 1)..].Split('/').Select(RemoteFiles.ToWindowsName);
        return Path.Combine([RemoteFiles.ToWindowsName(entry.Name), .. below]);
    }

    private static string FreeName(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(folder, $"{name} ({i.ToString(CultureInfo.InvariantCulture)}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    // ---- Back to the phone ----

    public bool HasDevice => device() is { IsOk: true };

    private bool CanRestoreSelected() => IsIdle && _selection.Count > 0 && HasDevice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RestoreConfirmText))]
    public partial bool IsConfirmingRestore { get; private set; }

    public string RestoreConfirmText => device() is { } d
        ? string.Format(CultureInfo.CurrentCulture, Formats.BrowserRestoreConfirm, _selection.Sum(e => e.Files.Count), d.Title)
        : "";

    [RelayCommand(CanExecute = nameof(CanRestoreSelected))]
    private void RestoreSelected() => IsConfirmingRestore = true;

    [RelayCommand]
    private void CancelRestore() => IsConfirmingRestore = false;

    [RelayCommand]
    private async Task ConfirmRestoreAsync()
    {
        IsConfirmingRestore = false;
        if (_folder is not { } folder || device() is not { IsOk: true } target || _selection.Count == 0)
        {
            return;
        }

        var files = _selection.SelectMany(e => e.Files).Distinct().ToList();
        await RunAsync(async token =>
        {
            var progress = new Progress<RestoreProgress>(p => ProgressText = p.Total > 0 ? string.Format(CultureInfo.CurrentCulture, Formats.BrowserRestoreProgress, Formats.Bytes(p.Done), Formats.Bytes(p.Total)) : Strings.RestoreStageFiles);
            var result = await backup.RestoreFilesAsync(target.Serial, folder, files, progress, token).ConfigureAwait(true);
            var lines = new List<string> { string.Format(CultureInfo.CurrentCulture, Formats.RestoreResultFiles, result.FilesRestored, result.FilesExisting) };
            if (result.FilesFailed > 0)
            {
                lines.Add(string.Format(CultureInfo.CurrentCulture, Formats.BackupResultFilesFailed, result.FilesFailed));
            }

            if (result.FilesNoCard > 0)
            {
                lines.Add(string.Format(CultureInfo.CurrentCulture, Formats.RestoreResultNoCard, result.FilesNoCard));
            }

            Message = string.Join(Environment.NewLine, lines);
        }, Strings.BrowserRestoreFailed).ConfigureAwait(true);
    }

    internal void OnDeviceChanged()
    {
        OnPropertyChanged(nameof(HasDevice));
        RestoreSelectedCommand.NotifyCanExecuteChanged();
    }
}
