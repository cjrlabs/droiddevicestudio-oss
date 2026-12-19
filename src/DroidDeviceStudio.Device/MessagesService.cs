using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Messages;

namespace DroidDeviceStudio.Device;

/// <summary>Android refused to hand out the data (a manufacturer that takes READ_SMS away from the adb shell).</summary>
public sealed class MessagesAccessException(string message) : Exception(message);

public interface IMessagesService
{
    /// <summary>All SMS (not RCS: those stay inside the messenger app), newest first.</summary>
    /// <exception cref="MessagesAccessException">The device doesn't let the adb shell read SMS.</exception>
    Task<IReadOnlyList<SmsMessage>> GetSmsAsync(string serial, CancellationToken cancellationToken);

    /// <summary>The call log, newest first.</summary>
    /// <exception cref="MessagesAccessException">The device doesn't let the adb shell read the call log.</exception>
    Task<IReadOnlyList<CallEntry>> GetCallsAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Number key (<see cref="MessageParsers.NumberKey"/>) → contact name; empty when contacts can't be read.</summary>
    Task<IReadOnlyDictionary<string, string>> GetContactNamesAsync(string serial, CancellationToken cancellationToken);

    /// <summary>All MMS with their text, attachment list and addresses (attachments themselves: <see cref="ReadAttachmentAsync"/>).</summary>
    /// <exception cref="MessagesAccessException">The device doesn't let the adb shell read MMS.</exception>
    Task<IReadOnlyList<MmsMessage>> GetMmsAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Thread id → the other participants; empty when Android doesn't hand it out.</summary>
    Task<IReadOnlyDictionary<long, IReadOnlyList<string>>> GetThreadParticipantsAsync(string serial, CancellationToken cancellationToken);

    /// <summary>One MMS attachment (picture, video …).</summary>
    /// <exception cref="MessagesAccessException">Android didn't hand it out.</exception>
    Task<byte[]> ReadAttachmentAsync(string serial, long partId, CancellationToken cancellationToken);
}

/// <summary>Plain adb shell: it holds READ_SMS, READ_CALL_LOG and READ_CONTACTS, so no companion and no prompt.</summary>
public sealed class MessagesService(IAdbShell shell) : IMessagesService
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(2);

    public async Task<IReadOnlyList<SmsMessage>> GetSmsAsync(string serial, CancellationToken cancellationToken)
        => MessageParsers.ParseSms(await QueryAsync(serial, MessageParsers.SmsCommand, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyList<CallEntry>> GetCallsAsync(string serial, CancellationToken cancellationToken)
        => MessageParsers.ParseCalls(await QueryAsync(serial, MessageParsers.CallsCommand, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyDictionary<string, string>> GetContactNamesAsync(string serial, CancellationToken cancellationToken)
    {
        try
        {
            return MessageParsers.ParseContactPhones(await QueryAsync(serial, MessageParsers.ContactPhonesCommand, cancellationToken).ConfigureAwait(false));
        }
        catch (MessagesAccessException)
        {
            return new Dictionary<string, string>();
        }
    }

    public async Task<IReadOnlyList<MmsMessage>> GetMmsAsync(string serial, CancellationToken cancellationToken)
    {
        var mms = await QueryAsync(serial, MessageParsers.MmsCommand, cancellationToken).ConfigureAwait(false);
        if (MessageParsers.CountRows(mms) == 0)
        {
            return [];
        }

        var parts = await QueryAsync(serial, MessageParsers.MmsPartsCommand, cancellationToken).ConfigureAwait(false);
        string addresses;
        try
        {
            addresses = await QueryAsync(serial, MessageParsers.MmsAddressesCommand, cancellationToken).ConfigureAwait(false);
        }
        catch (MessagesAccessException)
        {
            // Without the bulk URI: per message (slow, about a second each), in batches so one call stays short.
            var ids = MessageParsers.ParseMms(mms, "", "").Select(m => m.Id).ToList();
            var all = new System.Text.StringBuilder();
            foreach (var batch in ids.Chunk(50))
            {
                all.Append(await QueryAsync(serial, MessageParsers.MmsAddressesPerMessageCommand(batch), cancellationToken, TimeSpan.FromMinutes(3)).ConfigureAwait(false)).Append('\n');
            }

            addresses = all.ToString();
        }

        return MessageParsers.ParseMms(mms, parts, addresses);
    }

    public async Task<IReadOnlyDictionary<long, IReadOnlyList<string>>> GetThreadParticipantsAsync(string serial, CancellationToken cancellationToken)
    {
        try
        {
            var threads = await QueryAsync(serial, MessageParsers.ThreadsCommand, cancellationToken).ConfigureAwait(false);
            var canonical = await QueryAsync(serial, MessageParsers.CanonicalAddressesCommand, cancellationToken).ConfigureAwait(false);
            return MessageParsers.ParseThreadParticipants(threads, canonical);
        }
        catch (MessagesAccessException)
        {
            return new Dictionary<long, IReadOnlyList<string>>();
        }
    }

    public async Task<byte[]> ReadAttachmentAsync(string serial, long partId, CancellationToken cancellationToken)
    {
        // Through a file: the shell's output isn't binary-safe on every Android version (see ScreenshotService).
        var remote = $"/data/local/tmp/dds-part-{Guid.NewGuid():N}";
        try
        {
            var output = (await shell.RunAsync(serial, MessageParsers.ReadPartCommand(partId, remote), cancellationToken, ReadTimeout).ConfigureAwait(false)).Output;
            if (IsRefusal(output))
            {
                throw new MessagesAccessException(FirstException(output));
            }

            using var data = new MemoryStream();
            await shell.PullAsync(serial, remote, data, null, cancellationToken).ConfigureAwait(false);
            return data.ToArray();
        }
        finally
        {
            await shell.RunAsync(serial, $"rm -f {remote}", CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<string> QueryAsync(string serial, string command, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var output = (await shell.RunAsync(serial, command, cancellationToken, timeout ?? ReadTimeout).ConfigureAwait(false)).Output;
        return IsRefusal(output) ? throw new MessagesAccessException(FirstException(output)) : output;
    }

    /// <summary>"No result found." is an empty table; a refusal reads "Error while accessing provider … Exception".</summary>
    private static bool IsRefusal(string output)
        => output.Contains("Error while accessing provider", StringComparison.Ordinal) || output.Contains("SecurityException", StringComparison.Ordinal)
           || output.Contains("Unknown URI", StringComparison.Ordinal) || output.Contains("Unsupported URI", StringComparison.Ordinal);

    private static string FirstException(string output)
        => output.Split('\n').FirstOrDefault(l => l.Contains("Exception", StringComparison.Ordinal))?.Trim() ?? output.Trim();
}
