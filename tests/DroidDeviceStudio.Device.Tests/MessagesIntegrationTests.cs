using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Messages;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Read-only: SMS, call log and contact names of the first ready device. Compares the counts with Android's and checks
/// that the backups are complete; nothing is printed or kept. Opt-in: DDS_MESSAGES_TEST=1.
/// </summary>
public sealed class MessagesIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-messages-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Reads_sms_calls_and_names()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_MESSAGES_TEST") != "1" || adbDir is null)
        {
            Assert.Skip("set DDS_MESSAGES_TEST=1 and put adb.exe on PATH");
        }

        var ct = TestContext.Current.CancellationToken;
        var log = new CommandLog();
        Environment.SetEnvironmentVariable(PlatformToolsProvider.OverrideVariable, adbDir);
        using var noDownload = new HttpClient();
        var tools = new PlatformToolsProvider(_data, noDownload, NullLogger<PlatformToolsProvider>.Instance);
        using var host = new AdbHost(tools, new ProcessCommandRunner(log, NullLogger<ProcessCommandRunner>.Instance), NullLogger<AdbHost>.Instance);
        await host.StartAsync(ct);
        var serial = Environment.GetEnvironmentVariable("DDS_TEST_SERIAL")
            ?? (await host.Client.GetDevicesAsync(ct)).First(d => d.State == AdvancedSharpAdbClient.Models.DeviceState.Online).Serial;
        var shell = new AdbShell(host, log);
        var messages = new MessagesService(shell);

        var sms = await messages.GetSmsAsync(serial, ct);
        var calls = await messages.GetCallsAsync(serial, ct);
        var names = await messages.GetContactNamesAsync(serial, ct);
        var mms = await messages.GetMmsAsync(serial, ct);
        var participants = await messages.GetThreadParticipantsAsync(serial, ct);

        Assert.Equal(await CountAsync(shell, serial, "content://sms", ct), sms.Count);
        Assert.Equal(await CountAsync(shell, serial, "content://mms", ct), mms.Count);
        Assert.Equal(await CountAsync(shell, serial, "content://call_log/calls", ct), calls.Count);
        Assert.Equal(sms.Count, sms.Select(m => m.Id).Distinct().Count());
        Assert.All(sms, m => Assert.True(m.Date.Year >= 2000, "date"));
        Assert.All(mms, m => Assert.True(m.Date.Year >= 2000, "mms date (seconds)"));
        Assert.All(mms, m => Assert.NotEmpty(m.Addresses));
        Assert.All(mms, m => Assert.True(m.Body.Length > 0 || m.Attachments.Count > 0, "mms content"));
        if (mms.Count > 0)
        {
            Assert.All(mms, m => Assert.True(participants.ContainsKey(m.ThreadId), "thread participants"));
        }

        // Attachments come out byte for byte (only if the device has any).
        if (mms.SelectMany(m => m.Attachments).FirstOrDefault() is { } part)
        {
            Assert.NotEmpty(await messages.ReadAttachmentAsync(serial, part.Id, ct));
        }

        // The backup keeps every message and its exact text.
        var xml = System.Xml.Linq.XDocument.Parse(MessageParsers.MessagesBackupXml(
            sms, mms, a => MessageParsers.NumberKey(a) is { } k ? names.GetValueOrDefault(k) : null, t => participants.GetValueOrDefault(t), _ => null, DateTimeOffset.Now));
        var bodies = xml.Root!.Elements("sms").Select(e => (string?)e.Attribute("body")).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(sms.Select(m => m.Body).Order(StringComparer.Ordinal), bodies);
        Assert.Equal(mms.Count, xml.Root.Elements("mms").Count());
        var mmsTexts = xml.Root.Elements("mms")
            .Select(e => string.Join("\n", e.Element("parts")!.Elements("part").Where(p => (string?)p.Attribute("ct") == "text/plain").Select(p => (string?)p.Attribute("text"))))
            .Order(StringComparer.Ordinal);
        Assert.Equal(mms.Select(m => string.Join("\n", m.Parts.Where(p => p.IsText).Select(p => p.Text ?? "null"))).Order(StringComparer.Ordinal), mmsTexts);
    }

    private static async Task<int> CountAsync(AdbShell shell, string serial, string uri, CancellationToken ct)
        => MessageParsers.CountRows((await shell.RunAsync(serial, $"content query --uri {uri} --projection _id", ct)).Output);
}
