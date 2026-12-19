using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Contacts;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Contacts of the selected device through the companion: list with search and details, backup as one .vcf (Android's
/// own vCards), and import by handing a .vcf to the phone's Contacts app (the user confirms there).
/// </summary>
public sealed partial class ContactsPageViewModel : PageViewModel, IDisposable
{
    private const int PhotoSize = 96;

    private readonly ICompanionService _companion;
    private readonly ICommandLog _log;
    private IReadOnlyList<ContactItemViewModel> _all = [];
    private List<ContactItemViewModel> _selection = [];
    private string? _serial;
    private string? _loadedSerial;
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _work;
    private DeviceItemViewModel? _watched;
    private string? _exportPath;

    public ContactsPageViewModel(DevicesViewModel devices, ICompanionService companion, ICommandLog log)
    {
        Devices = devices;
        _companion = companion;
        _log = log;
        devices.PropertyChanged += OnDevicesChanged;
    }

    public DevicesViewModel Devices { get; }

    private DeviceItemViewModel? Device => Devices.Selected;

    // ---- Availability ----

    public string? UnavailableText => Device is null
        ? Strings.ContactsNeedDevice
        : Device.Feature(Features.ContactsBrowse) is { IsEnabled: false } state ? state.Reason ?? Strings.ContactsNeedDevice : null;

    public bool IsUnavailable => UnavailableText is not null;

    public bool IsAvailable => !IsUnavailable;

    // ---- List ----

    public ObservableCollection<ContactItemViewModel> Contacts { get; } = [];

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    partial void OnSearchTextChanged(string? value) => ApplyFilter();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowEmpty), nameof(CanAct))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowList), nameof(ShowEmpty))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool IsLoaded => _loadedSerial is not null;

    public bool ShowList => IsLoaded && !HasError && Contacts.Count > 0;

    public bool ShowEmpty => IsLoaded && !IsLoading && !HasError && Contacts.Count == 0;

    public string EmptyText => _all.Count == 0 ? Strings.ContactsEmpty : Strings.ContactsNoMatch;

    public string CountText => Contacts.Count == _all.Count
        ? string.Format(CultureInfo.CurrentCulture, Formats.ContactsCount, _all.Count)
        : string.Format(CultureInfo.CurrentCulture, Formats.ContactsCountFiltered, Contacts.Count, _all.Count);

    /// <summary>The contact shown on the right (the last one clicked).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent), nameof(ShowSelectHint))]
    public partial ContactItemViewModel? Current { get; set; }

    public bool HasCurrent => Current is not null;

    public bool ShowSelectHint => ShowList && Current is null;

    public bool HasSelection => _selection.Count > 0;

    /// <summary>From the list's selection (Ctrl/Shift for several).</summary>
    internal void SetSelection(IEnumerable<ContactItemViewModel> selected)
    {
        _selection = [.. selected];
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanExportSelected));
    }

    private void ApplyFilter()
    {
        var query = SearchText?.Trim();
        Contacts.Clear();
        foreach (var item in _all)
        {
            if (string.IsNullOrEmpty(query) || item.Matches(query))
            {
                Contacts.Add(item);
            }
        }

        if (Current is not null && !Contacts.Contains(Current))
        {
            Current = null;
        }

        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ShowSelectHint));
    }

    // ---- Loading ----

    public override void OnNavigatedTo() => Sync();

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        if (Device is not { } device || IsUnavailable)
        {
            return;
        }

        _load?.Cancel();
        var load = new CancellationTokenSource();
        _load = load;
        IsLoading = true;
        Error = null;
        var keep = Current?.Contact.Id;
        try
        {
            var contacts = await _companion.GetContactsAsync(device.Serial, load.Token).ConfigureAwait(true);
            DisposePhotos();
            _all = [.. contacts.Select(c => new ContactItemViewModel(c))];
            _loadedSerial = device.Serial;
            ApplyFilter();
            Current = keep is { } id ? Contacts.FirstOrDefault(c => c.Contact.Id == id) : null;
            _ = LoadPhotosAsync(device.Serial, load.Token);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _loadedSerial = device.Serial;
            DisposePhotos();
            _all = [];
            ApplyFilter();
            Error = UserError.From(Strings.ContactsLoadFailed, ex, CommandsText);
        }
        finally
        {
            if (ReferenceEquals(_load, load))
            {
                IsLoading = false;
                _load = null;
            }

            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(ShowList));
            OnPropertyChanged(nameof(ShowEmpty));
            OnPropertyChanged(nameof(CanAct));
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    /// <summary>Photos come after the list; a failure just leaves the initials.</summary>
    private async Task LoadPhotosAsync(string serial, CancellationToken token)
    {
        var items = _all.Where(c => c.Contact.HasPhoto).ToList();
        if (items.Count == 0)
        {
            return;
        }

        try
        {
            var photos = await _companion.GetContactPhotosAsync(serial, [.. items.Select(c => c.Contact.Id)], PhotoSize, token).ConfigureAwait(true);
            foreach (var item in items)
            {
                if (!token.IsCancellationRequested && photos.TryGetValue(item.Contact.Id, out var jpeg))
                {
                    using var stream = new MemoryStream(jpeg);
                    item.Photo = Bitmap.DecodeToWidth(stream, PhotoSize);
                }
            }
        }
#pragma warning disable CA1031 // Initials stay; the command log has the details.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private void DisposePhotos()
    {
        foreach (var item in _all)
        {
            var photo = item.Photo;
            item.Photo = null;
            photo?.Dispose();
        }
    }

    // ---- Backup and import ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct), nameof(CanExportSelected))]
    public partial bool IsWorking { get; private set; }

    public bool CanAct => IsLoaded && !IsLoading && !IsWorking && !HasError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    /// <summary>"Show in folder" after a backup.</summary>
    public bool HasExport => _exportPath is not null && Message is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    public partial UserError? ActionError { get; private set; }

    public bool HasActionError => ActionError is not null;

    /// <summary>"Contacts Galaxy Z Flip4 2026-12-03.vcf".</summary>
    public string SuggestedFileName
    {
        get
        {
            var invalid = Path.GetInvalidFileNameChars();
            var device = new string([.. (Device?.Title ?? "Android").Select(c => invalid.Contains(c) ? '_' : c)]).Trim();
            return $"{Strings.NavContacts} {device} {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.vcf";
        }
    }

    public bool CanExportSelected => CanAct && HasSelection;

    /// <summary>Writes the vCards of all contacts, or only the selected ones, into one file.</summary>
    internal async Task ExportAsync(string path, bool selectedOnly)
    {
        if (Device is not { } device || !CanAct)
        {
            return;
        }

        var ids = (selectedOnly ? _selection : _all).Select(c => c.Contact.Id).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        using var work = new CancellationTokenSource();
        _work = work;
        IsWorking = true;
        ActionError = null;
        _exportPath = null;
        Message = string.Format(CultureInfo.CurrentCulture, Formats.ContactsExporting, 0, ids.Count);
        try
        {
            var progress = new Progress<int>(done => Message = string.Format(CultureInfo.CurrentCulture, Formats.ContactsExporting, done, ids.Count));
            var vcards = await _companion.GetVcardsAsync(device.Serial, ids, progress, work.Token).ConfigureAwait(true);
            var ordered = ids.Where(vcards.ContainsKey).Select(id => vcards[id]).ToList();
            if (ordered.Count == 0)
            {
                throw new InvalidDataException("The device returned no vCards.");
            }

            // UTF-8 without BOM: some importers read a BOM as part of "BEGIN:VCARD".
            await File.WriteAllTextAsync(path, ContactParsers.JoinVcards(ordered), new UTF8Encoding(false), work.Token).ConfigureAwait(true);
            _exportPath = path;
            var text = string.Format(CultureInfo.CurrentCulture, Formats.ContactsExported, ordered.Count, Path.GetFileName(path));
            Message = ordered.Count < ids.Count
                ? text + " " + string.Format(CultureInfo.CurrentCulture, Formats.ContactsExportMissing, ids.Count - ordered.Count)
                : text;
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            Message = null;
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Message = null;
            ActionError = UserError.From(Strings.ContactsExportFailed, ex, CommandsText);
        }
        finally
        {
            _work = null;
            IsWorking = false;
            OnPropertyChanged(nameof(HasExport));
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    /// <summary>Hands a .vcf to the phone's Contacts app; the user picks the account and confirms there.</summary>
    internal async Task ImportAsync(string path)
    {
        if (Device is not { } device || !CanAct)
        {
            return;
        }

        ActionError = null;
        _exportPath = null;
        OnPropertyChanged(nameof(HasExport));
        int count;
        try
        {
            count = ContactParsers.CountVcards(await File.ReadAllTextAsync(path).ConfigureAwait(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ActionError = UserError.From(Strings.ContactsImportFailed, ex);
            return;
        }

        if (count == 0)
        {
            Message = null;
            ActionError = UserError.Plain(string.Format(CultureInfo.CurrentCulture, Formats.ContactsImportNotVcard, Path.GetFileName(path)));
            return;
        }

        using var work = new CancellationTokenSource();
        _work = work;
        IsWorking = true;
        Message = Strings.ContactsImportSending;
        try
        {
            if (await _companion.OpenVcardImportAsync(device.Serial, path, work.Token).ConfigureAwait(true))
            {
                Message = string.Format(CultureInfo.CurrentCulture, Formats.ContactsImportStarted, count);
            }
            else
            {
                Message = null;
                ActionError = UserError.Plain(Strings.ContactsImportNoApp);
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            Message = null;
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Message = null;
            ActionError = UserError.From(Strings.ContactsImportFailed, ex, CommandsText);
        }
        finally
        {
            _work = null;
            IsWorking = false;
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    [RelayCommand]
    private void ShowExportInFolder()
    {
        if (_exportPath is { } path && File.Exists(path))
        {
            UrlLauncher.ShowInFolder(path);
        }
    }

    [RelayCommand]
    private void DismissMessage()
    {
        Message = null;
        _exportPath = null;
        OnPropertyChanged(nameof(HasExport));
    }

    /// <summary>"Show details": what was asked on this device.</summary>
    public string CommandsText => Device is { } device ? CommandLogText.Format(_log.GetEntries(device.Serial), 30) : "–";

    // ---- Following the selected device ----

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.Selected))
        {
            Sync();
        }
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or "")
        {
            Sync();
        }
    }

    private void Sync()
    {
        if (_watched != Device)
        {
            if (_watched is not null)
            {
                _watched.PropertyChanged -= OnDeviceChanged;
            }

            _watched = Device;
            if (_watched is not null)
            {
                _watched.PropertyChanged += OnDeviceChanged;
            }
        }

        if (Device?.Serial != _serial)
        {
            _serial = Device?.Serial;
            _load?.Cancel();
            _load = null;
            _work?.Cancel();
            IsLoading = false;
            _loadedSerial = null;
            DisposePhotos();
            _all = [];
            _selection = [];
            Current = null;
            Error = null;
            ActionError = null;
            Message = null;
            _exportPath = null;
            ApplyFilter();
        }

        OnPropertyChanged(nameof(UnavailableText));
        OnPropertyChanged(nameof(IsUnavailable));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(HasSelection));

        if (IsAvailable && _loadedSerial is null && !IsLoading)
        {
            _ = LoadAsync();
        }
    }

    public void Dispose()
    {
        Devices.PropertyChanged -= OnDevicesChanged;
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }

        _load?.Cancel();
        _work?.Cancel();
        DisposePhotos();
    }
}

/// <summary>One line in the contact list and the details on the right.</summary>
public sealed partial class ContactItemViewModel(Contact contact) : ObservableObject
{
    public Contact Contact { get; } = contact;

    public string Name => Contact.Name.Length > 0 ? Contact.Name
        : First(Contact.Phones) ?? First(Contact.Emails) ?? Strings.ContactsNoName;

    /// <summary>First letter for the round placeholder when there is no photo.</summary>
    public string Initial => Name.FirstOrDefault(char.IsLetterOrDigit) is var c && c != default
        ? char.ToUpper(c, CultureInfo.CurrentCulture).ToString()
        : "#";

    /// <summary>Under the name in the list: first number, else e-mail, else company.</summary>
    public string Subtitle => First(Contact.Phones) ?? First(Contact.Emails) ?? Contact.Organization ?? "";

    private static string? First(IReadOnlyList<ContactValue> values) => values.Count > 0 ? values[0].Value : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPhoto), nameof(ShowInitial))]
    public partial Bitmap? Photo { get; set; }

    public bool HasPhoto => Photo is not null;

    public bool ShowInitial => Photo is null;

    public bool HasOrganization => Contact.Organization is not null;

    public IReadOnlyList<ContactLine> Phones { get; } = [.. contact.Phones.Select(p => new ContactLine(PhoneType(p), p.Value))];

    public IReadOnlyList<ContactLine> Emails { get; } = [.. contact.Emails.Select(e => new ContactLine(EmailType(e), e.Value))];

    public bool HasPhones => Phones.Count > 0;

    public bool HasEmails => Emails.Count > 0;

    /// <summary>"Google · SIM 1 · WhatsApp"; unknown account types (Meet, …) are left out.</summary>
    public string AccountsText => string.Join(" · ", Contact.Accounts
        .Select(ContactParsers.AccountKind)
        .Where(k => k != ContactAccountKind.Other)
        .Distinct()
        .Order()
        .Select(k => k switch
        {
            ContactAccountKind.Google => Strings.ContactsAccountGoogle,
            ContactAccountKind.Phone => Strings.ContactsAccountPhone,
            ContactAccountKind.Sim1 => Strings.ContactsAccountSim1,
            ContactAccountKind.Sim2 => Strings.ContactsAccountSim2,
            _ => Strings.ContactsAccountWhatsApp,
        }));

    public bool HasAccounts => AccountsText.Length > 0;

    /// <summary>Name, numbers (digits only too, so "0151 123" finds "+49 151 123"), e-mails, company.</summary>
    internal bool Matches(string query)
    {
        if (Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || (Contact.Organization?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)
            || Contact.Emails.Any(e => e.Value.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var digits = new string([.. query.Where(char.IsDigit)]);
        if (digits.Length < 3)
        {
            return false;
        }

        // Without the leading 0 of a national number, so it also matches the +49 form.
        var core = digits.TrimStart('0');
        return Contact.Phones.Any(p => new string([.. p.Value.Where(char.IsDigit)]).Contains(core.Length >= 3 ? core : digits, StringComparison.Ordinal));
    }

    // ContactsContract.CommonDataKinds.Phone.TYPE_*
    private static string PhoneType(ContactValue value) => value.Type switch
    {
        0 when value.Label is { } label => label,
        1 => Strings.ContactsTypeHome,
        2 => Strings.ContactsTypeMobile,
        3 => Strings.ContactsTypeWork,
        4 => Strings.ContactsTypeWorkFax,
        5 => Strings.ContactsTypeHomeFax,
        6 => Strings.ContactsTypePager,
        12 => Strings.ContactsTypeMain,
        17 => Strings.ContactsTypeWorkMobile,
        _ => Strings.ContactsTypeOther,
    };

    // ContactsContract.CommonDataKinds.Email.TYPE_*
    private static string EmailType(ContactValue value) => value.Type switch
    {
        0 when value.Label is { } label => label,
        1 => Strings.ContactsTypeHome,
        2 => Strings.ContactsTypeWork,
        4 => Strings.ContactsTypeMobile,
        _ => Strings.ContactsTypeOther,
    };
}

/// <summary>"Mobile  +49 151 1234567".</summary>
public sealed record ContactLine(string Type, string Value);
