using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.BackupContent;
using DroidDeviceStudio.Core.Messages;
using DroidDeviceStudio.Core.Settings;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>A contact read from the backup.</summary>
public sealed class BrowserContactViewModel(BackupContact contact)
{
    public string Name => contact.Name;

    public string Initial => contact.Name.Length > 0 && char.IsLetter(contact.Name[0]) ? char.ToUpper(contact.Name[0], CultureInfo.CurrentCulture).ToString() : "#";

    public string Details => string.Join(" · ", contact.Phones.Concat(contact.Emails).Prepend(contact.Organization ?? "").Where(s => s.Length > 0));

    public bool HasDetails => Details.Length > 0;

    internal bool Matches(string query)
        => contact.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
           || contact.Phones.Any(p => p.Replace(" ", "", StringComparison.Ordinal).Contains(query.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal))
           || contact.Emails.Any(e => e.Contains(query, StringComparison.OrdinalIgnoreCase))
           || (contact.Organization?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false);
}

/// <summary>One saved setting, as label and readable value.</summary>
public sealed record BrowserSettingViewModel(string Label, string Value);

public sealed partial class BackupBrowserViewModel
{
    private IReadOnlyList<BrowserContactViewModel> _allContacts = [];
    private IReadOnlyList<ConversationViewModel> _allConversations = [];
    private IReadOnlyList<CallItemViewModel> _allCalls = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsPassword), nameof(CanLoadRun))]
    public partial SnapshotItemViewModel? SelectedRun { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadRun))]
    public partial string? RunPassword { get; set; }

    /// <summary>Contents of the selected run are shown (and decrypted, if it was encrypted).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsPassword), nameof(CanLoadRun))]
    public partial bool IsRunLoaded { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadRun))]
    public partial bool IsLoadingRun { get; private set; }

    public bool HasRuns => Runs.Count > 0;

    public bool NeedsPassword => SelectedRun is { Snapshot.Encrypted: true } && !IsRunLoaded;

    public bool CanLoadRun => NeedsPassword && !IsLoadingRun && !string.IsNullOrEmpty(RunPassword);

    [ObservableProperty]
    public partial UserError? RunError { get; private set; }

    partial void OnRunsChanged(IReadOnlyList<SnapshotItemViewModel> value) => OnPropertyChanged(nameof(HasRuns));

    partial void OnSelectedRunChanged(SnapshotItemViewModel? value)
    {
        ClearPersonal();
        if (value is { Snapshot.Encrypted: false })
        {
            _ = LoadRunAsync();
        }
    }

    [RelayCommand]
    private async Task LoadRunAsync()
    {
        if (_folder is not { } folder || SelectedRun is not { } run || IsLoadingRun)
        {
            return;
        }

        IsLoadingRun = true;
        RunError = null;
        try
        {
            var files = await backup.ReadPersonalAsync(folder, run.Snapshot, RunPassword, CancellationToken.None).ConfigureAwait(true);
            if (SelectedRun != run)
            {
                return;
            }

            var parsed = await Task.Run(() => Parse(files)).ConfigureAwait(true);
            _allContacts = parsed.Contacts;
            _allConversations = parsed.Conversations;
            _allCalls = parsed.Calls;
            Settings = parsed.Settings;
            WifiNames = parsed.Wifi;
            RunPassword = null;
            IsRunLoaded = true;
            FilterPersonal();
        }
        catch (VaultPasswordException)
        {
            RunError = new UserError(Strings.RestoreWrongPassword, Strings.RestoreWrongPasswordHint, null);
        }
#pragma warning disable CA1031 // Shown in the browser.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            RunError = UserError.From(Strings.BrowserRunFailed, ex);
        }
        finally
        {
            IsLoadingRun = false;
        }
    }

    private sealed record Personal(
        IReadOnlyList<BrowserContactViewModel> Contacts, IReadOnlyList<ConversationViewModel> Conversations, IReadOnlyList<CallItemViewModel> Calls,
        IReadOnlyList<BrowserSettingViewModel> Settings, string? Wifi);

    private static Personal Parse(IReadOnlyDictionary<string, byte[]> files)
    {
        var contacts = files.TryGetValue(BackupFiles.Contacts, out var vcf)
            ? BackupReaders.ReadVcards(Encoding.UTF8.GetString(vcf)).Select(c => new BrowserContactViewModel(c)).ToList()
            : [];

        var conversations = new List<ConversationViewModel>();
        if (files.TryGetValue(BackupFiles.Messages, out var xml))
        {
            var messages = BackupReaders.ReadMessages(new MemoryStream(xml));
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var m in messages.Where(m => m.ContactName is not null && !m.Address.Contains('~', StringComparison.Ordinal)))
            {
                names[m.Address] = m.ContactName!;
            }

            var id = 0L;
            foreach (var thread in messages.GroupBy(m => m.Address, StringComparer.Ordinal))
            {
                var items = thread.Select(m => new MessageItemViewModel(new SmsMessage(++id, 0, m.Address, m.Date, m.Sent ? SmsKind.Sent : SmsKind.Received, true, null, BodyOf(m)))).ToList();
                var others = thread.Key.Split('~', StringSplitOptions.RemoveEmptyEntries);
                conversations.Add(new ConversationViewModel(thread.Key, items, others, a => names.GetValueOrDefault(a)));
            }
        }

        var calls = files.TryGetValue(BackupFiles.Calls, out var callXml)
            ? BackupReaders.ReadCalls(new MemoryStream(callXml)).Select(c => new CallItemViewModel(new CallEntry(0, c.Number, c.Date, c.Duration, c.Kind, 1, null, c.ContactName), null)).ToList()
            : [];

        var settings = new List<BrowserSettingViewModel>();
        string? wifi = null;
        if (files.TryGetValue(BackupFiles.Settings, out var json) && BackupStore.ReadSettings(json) is { } data)
        {
            foreach (var definition in SettingsCatalog.All)
            {
                if (data.Settings.FirstOrDefault(s => s.Id == definition.Id) is { } saved)
                {
                    settings.Add(new BrowserSettingViewModel(SettingTexts.Label(definition), SettingTexts.Value(definition, saved)));
                }
            }

            wifi = data.Wifi.Count == 0 ? null : string.Join(Environment.NewLine, data.Wifi.Select(w => w.Ssid));
        }

        return new Personal(contacts, [.. conversations.OrderByDescending(c => c.LastDate)], calls, settings, wifi);
    }

    private static string BodyOf(BackupMessage m) => m.Attachments == 0
        ? m.Text
        : (m.Text.Length > 0 ? m.Text + "\n" : "") + "📎 " + string.Format(CultureInfo.CurrentCulture, Formats.BrowserAttachments, m.Attachments);

    private void ClearPersonal()
    {
        _allContacts = [];
        _allConversations = [];
        _allCalls = [];
        Settings = [];
        WifiNames = null;
        IsRunLoaded = false;
        RunError = null;
        RunPassword = null;
        FilterPersonal();
    }

    // ---- Lists ----

    [ObservableProperty]
    public partial string? PersonalSearch { get; set; }

    partial void OnPersonalSearchChanged(string? value) => FilterPersonal();

    [ObservableProperty]
    public partial IReadOnlyList<BrowserContactViewModel> Contacts { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<ConversationViewModel> Conversations { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConversation))]
    public partial ConversationViewModel? CurrentConversation { get; set; }

    public bool HasConversation => CurrentConversation is not null;

    [ObservableProperty]
    public partial IReadOnlyList<CallItemViewModel> Calls { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSettings))]
    public partial IReadOnlyList<BrowserSettingViewModel> Settings { get; private set; } = [];

    public bool HasSettings => Settings.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWifi))]
    public partial string? WifiNames { get; private set; }

    public bool HasWifi => WifiNames is not null;

    public string ContactsText => IsRunLoaded ? CountText(Contacts.Count, _allContacts.Count, Formats.BrowserContactsCount) : "";

    public string MessagesText => IsRunLoaded ? CountText(Conversations.Count, _allConversations.Count, Formats.BrowserConversationsCount) : "";

    public string CallsText => IsRunLoaded ? CountText(Calls.Count, _allCalls.Count, Formats.BrowserCallsCount) : "";

    public string SettingsText => IsRunLoaded && !HasSettings && !HasWifi ? Strings.BrowserNoSettings : "";

    private static string CountText(int shown, int all, CompositeFormat format) => shown == all
        ? string.Format(CultureInfo.CurrentCulture, format, all)
        : string.Format(CultureInfo.CurrentCulture, Formats.BrowserFiltered, shown, all);

    private void FilterPersonal()
    {
        var query = PersonalSearch?.Trim() ?? "";
        Contacts = query.Length == 0 ? _allContacts : [.. _allContacts.Where(c => c.Matches(query))];
        Conversations = [.. _allConversations.Where(c => c.Matches(query))];
        if (CurrentConversation is not null && !Conversations.Contains(CurrentConversation))
        {
            CurrentConversation = null;
        }

        Calls = [.. _allCalls.Where(c => c.Matches(query))];
        OnPropertyChanged(nameof(ContactsText));
        OnPropertyChanged(nameof(MessagesText));
        OnPropertyChanged(nameof(CallsText));
        OnPropertyChanged(nameof(SettingsText));
    }
}
