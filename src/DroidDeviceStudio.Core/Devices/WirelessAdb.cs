using System.Globalization;
using System.Security.Cryptography;

namespace DroidDeviceStudio.Core.Devices;

/// <summary>A service a phone announces in the network: pairing (QR or code) or connecting after pairing.</summary>
/// <param name="Name">"dds-4f2a9c" for our QR code, "adb-R5CT…-AbCdEf" for a phone ready to connect.</param>
public sealed record MdnsService(string Name, MdnsServiceKind Kind, string Host, int Port)
{
    public string Address => $"{Host}:{Port.ToString(CultureInfo.InvariantCulture)}";
}

public enum MdnsServiceKind
{
    Pairing,
    Connect,
}

public enum PairOutcome
{
    Paired,
    WrongCode,
    Unreachable,
    Failed,
}

/// <summary>
/// Wireless debugging (Android 11+): the PC shows a QR code with a name and a one-time password, the phone scans it and
/// announces a pairing service under that name, <c>adb pair</c> finishes it. After that adb connects by itself whenever
/// the phone announces itself in the same network.
/// </summary>
public static class WirelessAdbParsers
{
    public const string PairingType = "_adb-tls-pairing._tcp";
    public const string ConnectType = "_adb-tls-connect._tcp";

    /// <summary>The classic way (any Android version): adbd listens on this port after <c>adb tcpip</c>.</summary>
    public const int TcpipPort = 5555;

    /// <summary>The WLAN address of the phone ("inet 192.168.178.20/24 …").</summary>
    public const string WifiAddressCommand = "ip -f inet addr show wlan0";

    /// <summary>"dds-" and 6 random characters: the name the phone announces after scanning our code.</summary>
    public static string NewServiceName() => "dds-" + RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", 6);

    /// <summary>A one-time password; only valid for this pairing.</summary>
    public static string NewPassword() => RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789", 12);

    /// <summary>What Android's "Pair device with QR code" scanner expects.</summary>
    public static string QrContent(string serviceName, string password) => $"WIFI:T:ADB;S:{serviceName};P:{password};;";

    /// <summary>
    /// <c>adb mdns services</c>: "List of discovered mdns services" and then "name\ttype\thost:port" (type may end in a dot).
    /// </summary>
    public static IReadOnlyList<MdnsService> ParseServices(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var services = new List<MdnsService>();
        foreach (var raw in output.Split('\n'))
        {
            var fields = raw.Trim().Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 3)
            {
                continue;
            }

            var type = fields[1].TrimEnd('.');
            MdnsServiceKind? kind = type == PairingType ? MdnsServiceKind.Pairing : type == ConnectType ? MdnsServiceKind.Connect : null;
            if (kind is { } k && SplitAddress(fields[^1]) is { } address)
            {
                services.Add(new MdnsService(fields[0], k, address.Host, address.Port));
            }
        }

        return services;
    }

    /// <summary>"192.168.1.5:37123" → host and port; IPv6 in brackets ("[fe80::1]:5555") as well.</summary>
    public static (string Host, int Port)? SplitAddress(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var colon = address.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(address.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            return null;
        }

        var host = address[..colon].Trim('[', ']');
        return host.Length == 0 ? null : (host, port);
    }

    /// <summary>
    /// <c>adb pair</c>: "Successfully paired to 192.168.1.5:37123 [guid=adb-…]" or "Failed: Wrong password or connection
    /// was dropped." / "Failed: Unable to start pairing client." / "error: …".
    /// </summary>
    public static PairOutcome ParsePair(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
        {
            return PairOutcome.Paired;
        }

        if (output.Contains("Wrong password", StringComparison.OrdinalIgnoreCase))
        {
            return PairOutcome.WrongCode;
        }

        return output.Contains("Unable to start pairing", StringComparison.OrdinalIgnoreCase)
            || output.Contains("connect", StringComparison.OrdinalIgnoreCase)
            || output.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            ? PairOutcome.Unreachable
            : PairOutcome.Failed;
    }

    /// <summary><c>adb connect</c>: "connected to …" / "already connected to …"; "failed to connect …", "cannot connect …" otherwise.</summary>
    public static bool ParseConnect(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var text = output.Trim();
        return (text.StartsWith("connected to", StringComparison.OrdinalIgnoreCase) || text.StartsWith("already connected", StringComparison.OrdinalIgnoreCase))
            && !text.Contains("failed", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The IPv4 address of wlan0, or null if the phone is not in a WLAN.</summary>
    public static string? ParseWifiAddress(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("inet ", StringComparison.Ordinal))
            {
                var address = line[5..].Split(' ', 2)[0];
                var slash = address.IndexOf('/', StringComparison.Ordinal);
                return slash > 0 ? address[..slash] : address;
            }
        }

        return null;
    }
}
