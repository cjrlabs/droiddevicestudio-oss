using System.Text;

namespace DroidDeviceStudio.Core.Devices;

/// <summary>Parses the output of <c>adb shell getprop</c> (<c>[key]: [value]</c> lines).</summary>
public static class Getprop
{
    /// <summary>
    /// Values can span several lines (a "[" starts a value, the matching "]" at a line end closes it).
    /// Malformed lines are skipped. Empty values are kept as empty strings.
    /// </summary>
    public static Dictionary<string, string> Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string? pendingKey = null;
        var pendingValue = new StringBuilder();

        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (pendingKey is not null)
            {
                if (line.EndsWith(']'))
                {
                    pendingValue.Append('\n').Append(line, 0, line.Length - 1);
                    result[pendingKey] = pendingValue.ToString();
                    pendingKey = null;
                }
                else
                {
                    pendingValue.Append('\n').Append(line);
                }

                continue;
            }

            if (!line.StartsWith('['))
            {
                continue;
            }

            var keyEnd = line.IndexOf("]: [", StringComparison.Ordinal);
            if (keyEnd < 0)
            {
                continue;
            }

            var key = line[1..keyEnd];
            var rest = line[(keyEnd + 4)..];
            if (rest.EndsWith(']'))
            {
                result[key] = rest[..^1];
            }
            else
            {
                pendingKey = key;
                pendingValue.Clear().Append(rest);
            }
        }

        return result;
    }

    /// <summary>The value, or null when missing or blank.</summary>
    public static string? Value(this IReadOnlyDictionary<string, string> props, string key)
        => props.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
