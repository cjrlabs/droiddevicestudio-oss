using DroidDeviceStudio.Device;
using Windows.Devices.Enumeration;
using Windows.Devices.Portable;

namespace DroidDeviceStudio.Mtp;

/// <summary>
/// Phones Windows sees over MTP. Windows' storage device watcher also reports USB sticks and card readers; those have
/// a drive letter and are left out.
/// </summary>
public sealed class MtpDevices : IMtpDevices, IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, MtpDevice> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MtpMediaSource> _sources = new(StringComparer.Ordinal);
    private readonly DeviceWatcher _watcher;

    public MtpDevices()
    {
        _watcher = DeviceInformation.CreateWatcher(StorageDevice.GetDeviceSelector());
        _watcher.Added += OnAdded;
        _watcher.Removed += OnRemoved;
        _watcher.Updated += OnUpdated;
        _watcher.Start();
    }

    public IReadOnlyList<MtpDevice> Devices
    {
        get
        {
            lock (_lock)
            {
                return [.. _devices.Values.OrderBy(d => d.Name, StringComparer.CurrentCulture)];
            }
        }
    }

    public event EventHandler? Changed;

    public IMediaSource Open(MtpDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        lock (_lock)
        {
            if (!_sources.TryGetValue(device.Id, out var source))
            {
                source = new MtpMediaSource(device);
                _sources[device.Id] = source;
            }

            return source;
        }
    }

    private void OnAdded(DeviceWatcher sender, DeviceInformation info)
    {
        if (!info.IsEnabled || IsDrive(info.Id))
        {
            return;
        }

        lock (_lock)
        {
            _devices[info.Id] = new MtpDevice(info.Id, info.Name);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        bool removed;
        lock (_lock)
        {
            removed = _devices.Remove(update.Id);
            _sources.Remove(update.Id);
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnUpdated(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        // "Enabled" flips when the phone switches its USB mode; the storage itself is checked when listing.
        if (update.Properties.TryGetValue("System.Devices.InterfaceEnabled", out var value) && value is bool enabled && !enabled)
        {
            OnRemoved(sender, update);
        }
    }

    /// <summary>USB sticks and card readers have a drive letter as their root path; MTP phones have none.</summary>
    private static bool IsDrive(string id)
    {
        try
        {
            return StorageDevice.FromId(id).Path is { Length: >= 2 } path && path[1] == ':';
        }
#pragma warning disable CA1031 // A device that can't be opened is no phone we can use either.
        catch (Exception)
#pragma warning restore CA1031
        {
            return true;
        }
    }

    public void Dispose()
    {
        _watcher.Added -= OnAdded;
        _watcher.Removed -= OnRemoved;
        _watcher.Updated -= OnUpdated;
        if (_watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
        {
            _watcher.Stop();
        }
    }
}
