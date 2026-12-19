namespace DroidDeviceStudio.Core.Shell;

/// <summary>
/// Rows of <c>adb shell content query … --projection a:b:c</c>, printed as <c>Row: N a=…, b=…, c=…</c>. Values are
/// not quoted, so a value runs until ", " followed by the next expected column name. Free text (an SMS body) goes into
/// the <b>last</b> column: it may contain anything, even line breaks, which continue on the next output lines.
/// </summary>
public static class ContentRows
{
    /// <summary>The value Android prints for a missing value.</summary>
    public const string Null = "NULL";

    public static IEnumerable<IReadOnlyDictionary<string, string>> Read(string output, IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
        {
            yield break;
        }

        string? record = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (IsRowStart(line, columns[0]))
            {
                if (record is not null && ReadRow(record, columns) is { } row)
                {
                    yield return row;
                }

                record = line;
            }
            else if (record is not null)
            {
                // A line break inside the last column's value.
                record += "\n" + line;
            }
        }

        if (record is not null && ReadRow(record.TrimEnd('\n'), columns) is { } last)
        {
            yield return last;
        }
    }

    /// <summary>Null for Android's "NULL" and for empty values.</summary>
    public static string? Value(IReadOnlyDictionary<string, string> row, string column)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.TryGetValue(column, out var value) && value.Length > 0 && value != Null ? value : null;
    }

    public static long? Number(IReadOnlyDictionary<string, string> row, string column)
        => long.TryParse(Value(row, column), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>"Row: 12 _id=" (digits, then the first column).</summary>
    private static bool IsRowStart(string line, string firstColumn)
    {
        if (!line.StartsWith("Row: ", StringComparison.Ordinal))
        {
            return false;
        }

        var i = 5;
        while (i < line.Length && char.IsAsciiDigit(line[i]))
        {
            i++;
        }

        return i > 5 && string.CompareOrdinal(line, i, " " + firstColumn + "=", 0, firstColumn.Length + 2) == 0;
    }

    private static Dictionary<string, string>? ReadRow(string record, IReadOnlyList<string> columns)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var position = record.IndexOf(' ', 5) + 1; // after "Row: N "
        for (var i = 0; i < columns.Count; i++)
        {
            var key = columns[i] + "=";
            if (string.CompareOrdinal(record, position, key, 0, key.Length) != 0)
            {
                return null;
            }

            var start = position + key.Length;
            var end = i + 1 < columns.Count ? record.IndexOf(", " + columns[i + 1] + "=", start, StringComparison.Ordinal) : record.Length;
            if (end < 0)
            {
                return null;
            }

            values[columns[i]] = record[start..end];
            position = end + 2;
        }

        return values;
    }
}
