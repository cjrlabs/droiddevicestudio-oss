using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Device;

public enum WirelessStage
{
    /// <summary>The QR code is shown; waiting for the phone to scan it.</summary>
    WaitingForPhone,

    Pairing,

    Connecting,
}

/// <summary>Pairing or connecting failed; <see cref="Outcome"/> says why.</summary>
public sealed class WirelessException(PairOutcome outcome, string? detail = null) : Exception(detail ?? outcome.ToString())
{
    public PairOutcome Outcome { get; } = outcome;
}

public interface IWirelessService
{
    /// <summary>
    /// Shows nothing itself: waits until the phone that scanned the QR code (<paramref name="serviceName"/>,
    /// <paramref name="password"/>) announces itself, pairs and connects. Returns the address it connected to.
    /// </summary>
    /// <exception cref="WirelessException">Pairing failed or the phone didn't show up for connecting.</exception>
    Task<string> PairWithQrAsync(string serviceName, string password, IProgress<WirelessStage>? progress, CancellationToken cancellationToken);

    /// <summary>The fallback: address and 6-digit code from "Pair device with pairing code" on the phone.</summary>
    /// <exception cref="WirelessException">Wrong code, unreachable, or the phone didn't show up for connecting.</exception>
    Task<string> PairWithCodeAsync(string address, string code, IProgress<WirelessStage>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// A phone on USB (any Android version) also over WLAN: <c>adb tcpip 5555</c>, then <c>adb connect</c>. Until it
    /// restarts. Returns the address, or null when the phone is not in a WLAN.
    /// </summary>
    /// <exception cref="WirelessException">The phone didn't answer over WLAN (other network, guest WLAN, firewall).</exception>
    Task<string?> SwitchToWifiAsync(string serial, CancellationToken cancellationToken);

    Task DisconnectAsync(string serial, CancellationToken cancellationToken);
}

/// <summary>Uses adb's own network discovery (<c>adb mdns services</c>); no mDNS code of our own.</summary>
public sealed class WirelessService(IAdbHost host, IAdbShell shell, ICommandRunner runner, IDeviceManager devices) : IWirelessService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ConnectWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan AutoConnectGrace = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(20);

    public async Task<string> PairWithQrAsync(string serviceName, string password, IProgress<WirelessStage>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(WirelessStage.WaitingForPhone);
        MdnsService pairing;
        while (true)
        {
            var found = (await DiscoverAsync(cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(s => s.Kind == MdnsServiceKind.Pairing && s.Name == serviceName);
            if (found is not null)
            {
                pairing = found;
                break;
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }

        return await PairAndConnectAsync(pairing.Address, pairing.Host, password, progress, cancellationToken).ConfigureAwait(false);
    }

    public Task<string> PairWithCodeAsync(string address, string code, IProgress<WirelessStage>? progress, CancellationToken cancellationToken)
    {
        var host = WirelessAdbParsers.SplitAddress(address)?.Host ?? throw new ArgumentException("Not an address: " + address, nameof(address));
        return PairAndConnectAsync(address, host, code, progress, cancellationToken);
    }

    private async Task<string> PairAndConnectAsync(string address, string phoneHost, string secret, IProgress<WirelessStage>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(WirelessStage.Pairing);
        var result = await AdbAsync(["pair", address, secret], cancellationToken).ConfigureAwait(false);
        var outcome = WirelessAdbParsers.ParsePair(result.Output + "\n" + result.ErrorOutput);
        if (outcome != PairOutcome.Paired)
        {
            throw new WirelessException(outcome, FirstLine(result));
        }

        progress?.Report(WirelessStage.Connecting);
        return await ConnectAfterPairingAsync(phoneHost, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// After pairing the phone announces its connect service (another port). adb usually connects by itself; if it
    /// doesn't within a few seconds, we connect.
    /// </summary>
    private async Task<string> ConnectAfterPairingAsync(string phoneHost, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectWait);
        try
        {
            DateTimeOffset? seen = null;
            while (true)
            {
                var service = (await DiscoverAsync(timeout.Token).ConfigureAwait(false))
                    .FirstOrDefault(s => s.Kind == MdnsServiceKind.Connect && s.Host == phoneHost);
                if (service is not null)
                {
                    if (devices.Devices.Any(d => d.Serial.StartsWith(service.Name + ".", StringComparison.Ordinal) || d.Serial == service.Address))
                    {
                        return service.Address;
                    }

                    seen ??= DateTimeOffset.UtcNow;
                    if (DateTimeOffset.UtcNow - seen > AutoConnectGrace && await ConnectAsync(service.Address, timeout.Token).ConfigureAwait(false))
                    {
                        return service.Address;
                    }
                }

                await Task.Delay(PollInterval, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WirelessException(PairOutcome.Unreachable, "The phone was paired but didn't show up for connecting.");
        }
    }

    public async Task<string?> SwitchToWifiAsync(string serial, CancellationToken cancellationToken)
    {
        var ip = WirelessAdbParsers.ParseWifiAddress((await shell.RunAsync(serial, WirelessAdbParsers.WifiAddressCommand, cancellationToken).ConfigureAwait(false)).Output);
        if (ip is null)
        {
            return null;
        }

        var port = WirelessAdbParsers.TcpipPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var tcpip = await AdbAsync(["-s", serial, "tcpip", port], cancellationToken, serial).ConfigureAwait(false);
        if (!tcpip.Succeeded)
        {
            throw new WirelessException(PairOutcome.Failed, FirstLine(tcpip));
        }

        // adbd restarts in network mode; give it a moment, then try a few times.
        var address = $"{ip}:{port}";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            if (await ConnectAsync(address, cancellationToken).ConfigureAwait(false))
            {
                return address;
            }
        }

        throw new WirelessException(PairOutcome.Unreachable, "No answer from " + address);
    }

    public async Task DisconnectAsync(string serial, CancellationToken cancellationToken)
    {
        var result = await AdbAsync(["disconnect", serial], cancellationToken, serial).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new IOException(FirstLine(result));
        }
    }

    private async Task<IReadOnlyList<MdnsService>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(new CommandRequest(host.Tools.AdbPath, ["mdns", "services"], Timeout: TimeSpan.FromSeconds(10), Quiet: true), cancellationToken).ConfigureAwait(false);
        return WirelessAdbParsers.ParseServices(result.Output);
    }

    private async Task<bool> ConnectAsync(string address, CancellationToken cancellationToken)
    {
        var result = await AdbAsync(["connect", address], cancellationToken).ConfigureAwait(false);
        return WirelessAdbParsers.ParseConnect(result.Output);
    }

    private Task<CommandResult> AdbAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? serial = null)
        => runner.RunAsync(new CommandRequest(host.Tools.AdbPath, arguments, serial, CommandTimeout), cancellationToken);

    private static string FirstLine(CommandResult result)
    {
        var text = string.IsNullOrWhiteSpace(result.Output) ? result.ErrorOutput : result.Output;
        return text.Trim().Split('\n')[0].Trim();
    }
}
