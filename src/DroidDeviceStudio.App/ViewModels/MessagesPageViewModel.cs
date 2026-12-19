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
using DroidDeviceStudio.Core.Messages;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>What a backup holds and how it is written.</summary>
public enum MessagesBackup
{
    /// <summary>SMS and MMS as XML of "SMS Backup &amp; Restore": that app can put them back on a phone.</summary>
    SmsXml,
    SmsText,
    CallsXml,
    CallsText,
}

/// <summary>
/// SMS/MMS conversations and the call log of the selected device, read through the adb shell; backups as XML of "SMS
/// Backup &amp; Restore" (restorable with that app) or as readable text.
/// </summary>
public sealed partial class MessagesPageViewModel : PageViewModel, IDisposable
{
    private const int PreviewWidth = 480;

    private readonly IMessagesService _messages;
    private readonly ICommandLog _log;
    private IReadOnlyList<SmsMessage> _sms = [];
    private IReadOnlyList<MmsMessage> _mms = [];
    private IReadOnlyList<CallEntry> _calls = [];
    private IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();
    private IReadOnlyDictionary<long, IReadOnlyList<string>> _participants = new Dictionary<long, IReadOnlyList<string>>();
    private List<ConversationViewModel> _conversations = [];
    private List<CallItemViewModel> _callItems = [];
    private string? _serial;
    private string? _loadedSerial;
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _previews;
    private DeviceItemViewModel? _watched;
    private string? _exportPath;

    public MessagesPageViewModel(DevicesViewModel devices, IMessagesService messages, ICommandLog log)
    {
        Devices = devices;
        _messages = messages;
        _log = log;
        devices.PropertyChanged += OnDevicesChanged;
    }

    public DevicesViewModel Devices { get; }

    private DeviceItemViewModel? Device => Devices.Selected;

    // ---- Availability ----

    public string? UnavailableText => Device is null
        ? Strings.MessagesNeedDevice
        : Device.Feature(Features.MessagesBrowse) is { IsEnabled: false } state ? state.Reason ?? Strings.MessagesNeedDevice : null;

    public bool IsUnavailable => UnavailableText is not null;

    public bool IsAvailable => !IsUnavailable;

    // ---- State ----

    /// <summary>0 = SMS/MMS, 1 = calls.</summary>
    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    partial void OnSearchTextChanged(string? value) => ApplyFilter();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct), nameof(ShowContent))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowContent))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool IsLoaded => _loadedSerial is not null;

    public bool ShowContent => IsLoaded && !HasError;

    // ---- SMS and MMS ----

    public ObservableCollection<ConversationViewModel> Conversations { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConversation))]
    public partial ConversationViewModel? CurrentConversation { get; set; }

    partial void OnCurrentConversationChanged(ConversationViewModel? value) => _ = LoadPreviewsAsync(value);

    public bool HasConversation => CurrentConversation is not null;

    public bool ShowSmsEmpty => ShowContent && Conversations.Count == 0;

    public string SmsEmptyText => _sms.Count + _mms.Count == 0 ? Strings.MessagesNoSms : Strings.MessagesNoMatch;

    public string SmsCountText => string.Format(CultureInfo.CurrentCulture, Formats.MessagesSmsCount, _sms.Count + _mms.Count, _conversations.Count);

    // ---- Calls ----

    public ObservableCollection<CallItemViewModel> Calls { get; } = [];

    public bool ShowCallsEmpty => ShowContent && Calls.Count == 0;

    public string CallsEmptyText => _calls.Count == 0 ? Strings.MessagesNoCalls : Strings.MessagesNoMatch;

    public string CallsCountText => string.Format(CultureInfo.CurrentCulture, Formats.MessagesCallsCount, _calls.Count);

    private void ApplyFilter()
    {
        var query = SearchText?.Trim() ?? "";
        Conversations.Clear();
        foreach (var conversation in _conversations.Where(c => c.Matches(query)))
        {
            Conversations.Add(conversation);
        }

        if (CurrentConversation is not null && !Conversations.Contains(CurrentConversation))
        {
            CurrentConversation = null;
        }

        Calls.Clear();
        foreach (var call in _callItems.Where(c => c.Matches(query)))
        {
            Calls.Add(call);
        }

        OnPropertyChanged(nameof(ShowSmsEmpty));
        OnPropertyChanged(nameof(SmsEmptyText));
        OnPropertyChanged(nameof(ShowCallsEmpty));
        OnPropertyChanged(nameof(CallsEmptyText));
        OnPropertyChanged(nameof(SmsCountText));
        OnPropertyChanged(nameof(CallsCountText));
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
        var keep = CurrentConversation?.Key;
        try
        {
            var token = load.Token;
            _sms = await _messages.GetSmsAsync(device.Serial, token).ConfigureAwait(true);
            _mms = await _messages.GetMmsAsync(device.Serial, token).ConfigureAwait(true);
            _calls = await _messages.GetCallsAsync(device.Serial, token).ConfigureAwait(true);
            _names = await _messages.GetContactNamesAsync(device.Serial, token).ConfigureAwait(true);
            _participants = await _messages.GetThreadParticipantsAsync(device.Serial, token).ConfigureAwait(true);
            _loadedSerial = device.Serial;

            // Android groups SMS and MMS by thread; each conversation lists its messages oldest first, like a chat.
            var items = _sms.Select(m => new MessageItemViewModel(m))
                .Concat(_mms.Select(m => new MessageItemViewModel(m, m.Sender is { } sender ? NameOf(sender) ?? sender : null)));
            _conversations = [.. items
                .GroupBy(m => m.ThreadId != 0 ? "t" + m.ThreadId.ToString(CultureInfo.InvariantCulture) : "a" + m.FallbackAddress)
                .Select(g =>
                {
                    var messages = g.OrderBy(m => m.Date).ThenBy(m => m.SortId).ToList();
                    var thread = messages[0].ThreadId;
                    var others = _participants.TryGetValue(thread, out var known) && known.Count > 0
                        ? known
                        : [.. messages.SelectMany(m => m.OtherAddresses).Distinct(StringComparer.Ordinal)];
                    return new ConversationViewModel(g.Key, messages, others, NameOf);
                })
                .OrderByDescending(c => c.LastDate)];
            _callItems = [.. _calls.Select(c => new CallItemViewModel(c, NameOf(c.Number)))];
            ApplyFilter();
            CurrentConversation = keep is null ? null : Conversations.FirstOrDefault(c => c.Key == keep);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _loadedSerial = device.Serial;
            _sms = [];
            _mms = [];
            _calls = [];
            _conversations = [];
            _callItems = [];
            ApplyFilter();
            var error = UserError.From(Strings.MessagesLoadFailed, ex, CommandsText);
            Error = ex is MessagesAccessException ? error with { Hint = Strings.MessagesAccessDenied } : error;
        }
        finally
        {
            if (ReferenceEquals(_load, load))
            {
                IsLoading = false;
                _load = null;
            }

            load.Dispose();
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(ShowContent));
            OnPropertyChanged(nameof(ShowSmsEmpty));
            OnPropertyChanged(nameof(ShowCallsEmpty));
            OnPropertyChanged(nameof(CanAct));
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    /// <summary>The contact name for a number or sender, if the phone knows one.</summary>
    private string? NameOf(string address)
        => MessageParsers.NumberKey(address) is { } key && _names.TryGetValue(key, out var name) ? name : null;

    /// <summary>Pictures of the opened conversation, one after the other; stops when another one is opened.</summary>
    private async Task LoadPreviewsAsync(ConversationViewModel? conversation)
    {
        _previews?.Cancel();
        if (conversation is null || _serial is not { } serial)
        {
            return;
        }

        using var previews = new CancellationTokenSource();
        _previews = previews;
        foreach (var attachment in conversation.Messages.SelectMany(m => m.Attachments).Where(a => a.IsImage && a.Preview is null && !a.PreviewFailed))
        {
            if (previews.IsCancellationRequested)
            {
                break;
            }

            try
            {
                var data = await _messages.ReadAttachmentAsync(serial, attachment.Part.Id, previews.Token).ConfigureAwait(true);
                using var stream = new MemoryStream(data);
                attachment.Preview = Bitmap.DecodeToWidth(stream, PreviewWidth);
            }
            catch (OperationCanceledException) when (previews.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A picture that can't be shown keeps its name and save button.
            catch (Exception)
#pragma warning restore CA1031
            {
                attachment.PreviewFailed = true;
            }
        }

        if (ReferenceEquals(_previews, previews))
        {
            _previews = null;
        }
    }

    // ---- Backup ----

    public bool CanAct => IsLoaded && !IsLoading && !IsWorking && !HasError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsWorking { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    public bool HasExport => _exportPath is not null && Message is not null && !IsWorking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    public partial UserError? ActionError { get; private set; }

    public bool HasActionError => ActionError is not null;

    /// <summary>"SMS &amp; MMS Galaxy Z Flip4 2026-12-03" / "Calls …" (the view adds .xml or .txt).</summary>
    public string SuggestedFileName(bool calls)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var device = new string([.. (Device?.Title ?? "Android").Select(c => invalid.Contains(c) ? '_' : c)]).Trim();
        return $"{(calls ? Strings.MessagesTabCalls : Strings.MessagesTabSms)} {device} {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
    }

    internal async Task ExportAsync(string path, MessagesBackup kind)
    {
        if (!CanAct || _loadedSerial is not { } serial)
        {
            return;
        }

        ActionError = null;
        IsWorking = true;
        OnPropertyChanged(nameof(HasExport));
        try
        {
            string text;
            int count;
            var missing = 0;
            switch (kind)
            {
                case MessagesBackup.SmsXml:
                    var attachments = new Dictionary<long, byte[]>();
                    var parts = _mms.SelectMany(m => m.Attachments).ToList();
                    for (var i = 0; i < parts.Count; i++)
                    {
                        Message = string.Format(CultureInfo.CurrentCulture, Formats.MessagesReadingAttachments, i + 1, parts.Count);
                        try
                        {
                            attachments[parts[i].Id] = await _messages.ReadAttachmentAsync(serial, parts[i].Id, CancellationToken.None).ConfigureAwait(true);
                        }
                        catch (MessagesAccessException)
                        {
                            missing++;
                        }
                    }

                    text = MessageParsers.MessagesBackupXml(_sms, _mms, NameOf, t => _participants.GetValueOrDefault(t), id => attachments.GetValueOrDefault(id), DateTimeOffset.Now);
                    count = _sms.Count + _mms.Count;
                    break;
                case MessagesBackup.SmsText:
                    text = ConversationsText();
                    count = _sms.Count + _mms.Count;
                    break;
                case MessagesBackup.CallsXml:
                    text = MessageParsers.CallsBackupXml(_calls, NameOf, DateTimeOffset.Now);
                    count = _calls.Count;
                    break;
                default:
                    text = CallsText();
                    count = _calls.Count;
                    break;
            }

            await File.WriteAllTextAsync(path, text, new UTF8Encoding(false)).ConfigureAwait(true);
            _exportPath = path;
            var saved = string.Format(CultureInfo.CurrentCulture, Formats.MessagesExported, count, Path.GetFileName(path));
            if (missing > 0)
            {
                saved += " " + string.Format(CultureInfo.CurrentCulture, Formats.MessagesAttachmentsMissing, missing);
            }

            Message = kind == MessagesBackup.SmsXml ? saved + " " + Strings.MessagesRestoreHint : saved;
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Message = null;
            ActionError = UserError.From(Strings.MessagesExportFailed, ex, CommandsText);
        }
        finally
        {
            IsWorking = false;
            OnPropertyChanged(nameof(HasExport));
        }
    }

    /// <summary>Saves one attachment from the chat.</summary>
    internal async Task SaveAttachmentAsync(AttachmentViewModel attachment, string path)
    {
        if (_loadedSerial is not { } serial)
        {
            return;
        }

        ActionError = null;
        try
        {
            var data = await _messages.ReadAttachmentAsync(serial, attachment.Part.Id, CancellationToken.None).ConfigureAwait(true);
            await File.WriteAllBytesAsync(path, data).ConfigureAwait(true);
            _exportPath = path;
            Message = string.Format(CultureInfo.CurrentCulture, Formats.MessagesAttachmentSaved, Path.GetFileName(path));
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            ActionError = UserError.From(Strings.MessagesAttachmentSaveFailed, ex, CommandsText);
        }

        OnPropertyChanged(nameof(HasExport));
    }

    /// <summary>One block per conversation, oldest message first: "[03.12.2026 14:05] → text".</summary>
    private string ConversationsText()
    {
        var text = new StringBuilder();
        foreach (var conversation in _conversations)
        {
            text.Append("=== ").Append(conversation.Title);
            if (conversation.Title != conversation.Address && conversation.Address.Length > 0)
            {
                text.Append(" (").Append(conversation.Address).Append(')');
            }

            text.AppendLine(" ===");
            foreach (var message in conversation.Messages)
            {
                text.Append('[').Append(message.Date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)).Append("] ")
                    .Append(message.IsSent ? "→" : "←").Append(' ');
                if (message.SenderName is { } sender)
                {
                    text.Append(sender).Append(": ");
                }

                text.AppendLine(message.Body.Replace("\n", Environment.NewLine + "    ", StringComparison.Ordinal));
                foreach (var attachment in message.Attachments)
                {
                    text.Append("    [").Append(Strings.MessagesAttachment).Append(": ").Append(attachment.Name).AppendLine("]");
                }
            }

            text.AppendLine();
        }

        return text.ToString();
    }

    private string CallsText()
    {
        var text = new StringBuilder();
        foreach (var call in _callItems)
        {
            text.Append(call.DateText).Append('\t').Append(call.KindText).Append('\t').Append(call.Title);
            if (call.Title != call.Entry.Number && call.Entry.Number.Length > 0)
            {
                text.Append(" (").Append(call.Entry.Number).Append(')');
            }

            if (call.HasDuration)
            {
                text.Append('\t').Append(call.DurationText);
            }

            text.AppendLine();
        }

        return text.ToString();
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

    public string CommandsText => Device is { } device ? CommandLogText.Format(_log.GetEntries(device.Serial), 20) : "–";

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
            _previews?.Cancel();
            IsLoading = false;
            _loadedSerial = null;
            _sms = [];
            _mms = [];
            _calls = [];
            _conversations = [];
            _callItems = [];
            _names = new Dictionary<string, string>();
            _participants = new Dictionary<long, IReadOnlyList<string>>();
            CurrentConversation = null;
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
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(CanAct));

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
        _previews?.Cancel();
    }
}

/// <summary>One conversation (SMS and MMS of a thread): list entry on the left, chat on the right.</summary>
public sealed class ConversationViewModel
{
    internal ConversationViewModel(string key, IReadOnlyList<MessageItemViewModel> messages, IReadOnlyList<string> others, Func<string, string?> nameOf)
    {
        Key = key;
        var addresses = others.Count > 0 ? others : [.. messages.Select(m => m.FallbackAddress).Where(a => a.Length > 0).Distinct(StringComparer.Ordinal).Take(1)];
        Address = string.Join(", ", addresses);
        var names = addresses.Select(a => nameOf(a) ?? a).ToList();
        Name = addresses.Any(a => nameOf(a) is not null) ? string.Join(", ", names) : null;
        IsGroup = addresses.Count > 1;
        Messages = messages;
        var last = messages[^1];
        LastDate = last.Date;
        Preview = (last.Body.Length > 0 ? last.Body : last.Attachments.Count > 0 ? "📎 " + last.Attachments[0].Name : "").ReplaceLineEndings(" ");
        UnreadCount = messages.Count(m => m.IsUnread);
    }

    internal string Key { get; }

    /// <summary>Numbers of the other participants, comma-separated.</summary>
    public string Address { get; }

    public string? Name { get; }

    public bool IsGroup { get; }

    public string Title => Name ?? (Address.Length > 0 ? Address : Strings.MessagesUnknownNumber);

    public string Initial => IsGroup ? "👥" : Name is { Length: > 0 } name && char.IsLetter(name[0]) ? char.ToUpper(name[0], CultureInfo.CurrentCulture).ToString() : "#";

    public IReadOnlyList<MessageItemViewModel> Messages { get; }

    public DateTimeOffset LastDate { get; }

    public string Preview { get; }

    public string DateText => MessageDates.Short(LastDate);

    public int UnreadCount { get; }

    public bool HasUnread => UnreadCount > 0;

    internal bool Matches(string query)
        => query.Length == 0
           || Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
           || Address.Contains(query, StringComparison.OrdinalIgnoreCase)
           || Messages.Any(m => m.Body.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                                || m.Attachments.Any(a => a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)));
}

/// <summary>One bubble: an SMS or an MMS (text plus attachments).</summary>
public sealed class MessageItemViewModel
{
    internal MessageItemViewModel(SmsMessage sms)
    {
        ThreadId = sms.ThreadId;
        SortId = sms.Id;
        Date = sms.Date;
        Body = sms.Body;
        IsSent = sms.Kind is SmsKind.Sent or SmsKind.Outbox or SmsKind.Failed or SmsKind.Queued;
        IsUnread = !sms.Read && sms.Kind == SmsKind.Received;
        FallbackAddress = sms.Address;
        OtherAddresses = sms.Address.Length > 0 ? [sms.Address] : [];
        Attachments = [];
        StatusText = sms.Kind switch
        {
            SmsKind.Failed => Strings.MessagesStatusFailed,
            SmsKind.Draft => Strings.MessagesStatusDraft,
            SmsKind.Outbox or SmsKind.Queued => Strings.MessagesStatusQueued,
            _ => null,
        };
    }

    /// <param name="senderName">Shown above received group messages: who wrote it.</param>
    internal MessageItemViewModel(MmsMessage mms, string? senderName)
    {
        ThreadId = mms.ThreadId;
        SortId = mms.Id;
        Date = mms.Date;
        Body = mms.Body;
        IsSent = mms.IsSent;
        IsUnread = !mms.Read && !mms.IsSent;
        OtherAddresses = mms.OtherAddresses;
        FallbackAddress = OtherAddresses.Count > 0 ? OtherAddresses[0] : "";
        SenderName = senderName;
        Attachments = [.. mms.Attachments.Select(p => new AttachmentViewModel(p))];
        StatusText = mms.Box switch
        {
            MmsBox.Failed => Strings.MessagesStatusFailed,
            MmsBox.Draft => Strings.MessagesStatusDraft,
            MmsBox.Outbox => Strings.MessagesStatusQueued,
            _ => null,
        };
    }

    internal long ThreadId { get; }

    internal long SortId { get; }

    internal string FallbackAddress { get; }

    internal IReadOnlyList<string> OtherAddresses { get; }

    internal bool IsUnread { get; }

    public DateTimeOffset Date { get; }

    public string Body { get; }

    public bool HasBody => Body.Length > 0;

    /// <summary>Right-aligned and in the accent color, like in a messenger.</summary>
    public bool IsSent { get; }

    public string? SenderName { get; }

    public bool HasSenderName => SenderName is not null;

    public IReadOnlyList<AttachmentViewModel> Attachments { get; }

    public bool HasAttachments => Attachments.Count > 0;

    public string TimeText => Date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>"Not sent", "Draft" …: only when it isn't a normal sent or received message.</summary>
    public string? StatusText { get; }

    public bool HasStatus => StatusText is not null;
}

/// <summary>A picture, video or other file in an MMS; pictures get a preview when the conversation is opened.</summary>
public sealed partial class AttachmentViewModel(MmsPart part) : ObservableObject
{
    public MmsPart Part { get; } = part;

    public string Name => Part.DisplayName;

    public bool IsImage => Part.IsImage;

    public string Extension => Path.GetExtension(Name).TrimStart('.') is { Length: > 0 } extension ? extension : "bin";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview), nameof(ShowFile))]
    public partial Bitmap? Preview { get; set; }

    public bool HasPreview => Preview is not null;

    /// <summary>Not a picture, or the picture couldn't be read: name and save button only.</summary>
    public bool ShowFile => Preview is null;

    internal bool PreviewFailed { get; set; }
}

/// <summary>One line of the call log.</summary>
public sealed class CallItemViewModel(CallEntry entry, string? contactName)
{
    public CallEntry Entry { get; } = entry;

    /// <summary>Contact name now, else the name stored with the call, else the number. Hidden numbers say so.</summary>
    public string Title => contactName ?? Entry.Name ?? (Entry.Presentation != 1 || Entry.Number.Length == 0 ? Strings.MessagesUnknownNumber : Entry.Number);

    public string Subtitle => Title != Entry.Number ? Entry.Number : "";

    public string KindText => Entry.Kind switch
    {
        CallKind.Outgoing => Strings.CallsOutgoing,
        CallKind.Missed => Strings.CallsMissed,
        CallKind.Voicemail => Strings.CallsVoicemail,
        CallKind.Rejected => Strings.CallsRejected,
        CallKind.Blocked => Strings.CallsBlocked,
        CallKind.AnsweredElsewhere => Strings.CallsElsewhere,
        _ => Strings.CallsIncoming,
    };

    /// <summary>Missed, rejected, blocked: shown in red.</summary>
    public bool IsProblem => Entry.Kind is CallKind.Missed or CallKind.Rejected or CallKind.Blocked;

    public string Arrow => Entry.Kind == CallKind.Outgoing ? "↗" : "↙";

    public string DateText => Entry.Date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public bool HasDuration => Entry.Duration > TimeSpan.Zero;

    public string DurationText => Entry.Duration.TotalHours >= 1
        ? Entry.Duration.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
        : Entry.Duration.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    internal bool Matches(string query)
        => query.Length == 0
           || Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
           || Entry.Number.Contains(query, StringComparison.OrdinalIgnoreCase);
}

internal static class MessageDates
{
    /// <summary>Time today, else the date (as in the phone's message list).</summary>
    public static string Short(DateTimeOffset date)
    {
        var local = date.ToLocalTime();
        return local.Date == DateTime.Today
            ? local.ToString("t", CultureInfo.CurrentCulture)
            : local.ToString("d", CultureInfo.CurrentCulture);
    }
}
