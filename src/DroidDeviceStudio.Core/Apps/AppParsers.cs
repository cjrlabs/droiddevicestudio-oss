using System.Globalization;
using System.Text.Json;

namespace DroidDeviceStudio.Core.Apps;

/// <summary>Parsers for package outputs. Pure functions; unknown or malformed input gives fewer values, never an exception.</summary>
public static class AppParsers
{
    /// <summary>
    /// <c>dumpsys package packages</c>: one block per package under "Packages:". The later "Hidden system packages:"
    /// section repeats the factory versions of updated system apps and is ignored. Packages not installed for
    /// <paramref name="userId"/> (other users, work profile, removed with <c>--user</c>) are left out; with
    /// <paramref name="includeRemoved"/>, system apps removed for this user come back marked
    /// <see cref="AppPackage.IsRemoved"/>, so they can be restored.
    /// </summary>
    public static IReadOnlyList<AppPackage> ParsePackages(string output, int userId = 0, bool includeRemoved = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        var result = new List<AppPackage>();
        var userPrefix = $"User {userId.ToString(CultureInfo.InvariantCulture)}:";
        Block? current = null;
        var inPackages = false;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                // A new top-level section. Only "Packages:" counts.
                Flush();
                inPackages = line.StartsWith("Packages:", StringComparison.Ordinal);
                continue;
            }

            if (!inPackages)
            {
                continue;
            }

            var trimmed = line.TrimStart();
            if (line.StartsWith("  Package [", StringComparison.Ordinal))
            {
                Flush();
                var end = line.IndexOf(']', StringComparison.Ordinal);
                current = end > 11 ? new Block(line[11..end]) : null;
                continue;
            }

            if (current is null)
            {
                continue;
            }

            if (trimmed.StartsWith("static library:", StringComparison.Ordinal))
            {
                current.IsStaticLibrary = true;
                continue;
            }

            if (trimmed.StartsWith("User ", StringComparison.Ordinal))
            {
                current.InUser = trimmed.StartsWith(userPrefix, StringComparison.Ordinal);
                if (current.InUser)
                {
                    current.SeenUser = true;
                    ReadTokens(trimmed[userPrefix.Length..], current.User);
                }

                continue;
            }

            if (current.InUser)
            {
                // Indented lines under "User N:" (firstInstallTime=…).
                var eq = trimmed.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    current.User.TryAdd(trimmed[..eq], trimmed[(eq + 1)..]);
                }

                continue;
            }

            // Package-level "key=value" lines; versionCode shares its line with minSdk/targetSdk.
            if (trimmed.StartsWith("versionCode=", StringComparison.Ordinal))
            {
                ReadTokens(trimmed, current.Values);
            }
            else
            {
                var eq = trimmed.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    current.Values.TryAdd(trimmed[..eq], trimmed[(eq + 1)..]);
                }
            }
        }

        Flush();
        return result;

        void Flush()
        {
            if (current is not null && current.ToPackage(includeRemoved) is { } package)
            {
                result.Add(package);
            }

            current = null;
        }
    }

    /// <summary>
    /// The per-app arrays at the end of <c>dumpsys diskstats</c> ("Package Names", "App Sizes", "App Data Sizes",
    /// "Cache Sizes"), matched by position.
    /// </summary>
    public static IReadOnlyDictionary<string, AppSize> ParseAppSizes(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        string[]? names = null;
        long[]? app = null, data = null, cache = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("Package Names: ", StringComparison.Ordinal))
            {
                names = ReadArray(line["Package Names: ".Length..], e => e.GetString() ?? "");
            }
            else if (line.StartsWith("App Sizes: ", StringComparison.Ordinal))
            {
                app = ReadArray(line["App Sizes: ".Length..], e => e.GetInt64());
            }
            else if (line.StartsWith("App Data Sizes: ", StringComparison.Ordinal))
            {
                data = ReadArray(line["App Data Sizes: ".Length..], e => e.GetInt64());
            }
            else if (line.StartsWith("Cache Sizes: ", StringComparison.Ordinal))
            {
                cache = ReadArray(line["Cache Sizes: ".Length..], e => e.GetInt64());
            }
        }

        var result = new Dictionary<string, AppSize>(StringComparer.Ordinal);
        if (names is null || app is null || data is null || cache is null
            || app.Length != names.Length || data.Length != names.Length || cache.Length != names.Length)
        {
            return result;
        }

        for (var i = 0; i < names.Length; i++)
        {
            result.TryAdd(names[i], new AppSize(app[i], data[i], cache[i]));
        }

        return result;
    }

    /// <summary><c>pm list packages</c> output ("package:com.x" per line) → package names.</summary>
    public static IReadOnlySet<string> ParsePackageList(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("package:", StringComparison.Ordinal) && l.Length > 8)
            .Select(l => l[8..])
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary><c>pm path com.x</c> → the APK paths on the device, in order (base first, then the splits).</summary>
    public static IReadOnlyList<string> ParsePmPath(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return [.. output.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("package:/", StringComparison.Ordinal) && l.EndsWith(".apk", StringComparison.Ordinal))
            .Select(l => l[8..])];
    }

    /// <summary>
    /// Apps disabled in their manifest show <c>enabled=0</c> (default) in dumpsys; only <c>pm list packages -d</c>
    /// knows. Marks those as <see cref="AppEnabledState.Disabled"/>.
    /// </summary>
    public static IReadOnlyList<AppPackage> WithDisabled(IReadOnlyList<AppPackage> packages, IReadOnlySet<string> disabled)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(disabled);
        // Only the default state is ambiguous; pm -d also lists the explicit states (incl. "until used").
        return [.. packages.Select(p => p.EnabledState == AppEnabledState.Default && disabled.Contains(p.PackageName)
            ? p with { EnabledState = AppEnabledState.Disabled }
            : p)];
    }

    /// <summary>
    /// <c>pm uninstall</c> prints "Success" or "Failure [CODE]" / "Failure [CODE: text]"; <c>pm enable/disable-user</c>
    /// print "Package x new state: …" or a Java exception ("Exception occurred while executing …"); <c>pm install-existing</c>
    /// prints "Package x installed for user: 0" or "Package x doesn't exist".
    /// </summary>
    public static PmResult ParsePmResult(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        // "Package x installed for user: 0" is pm install-existing's success.
        if (lines.Any(l => l == "Success" || l.StartsWith("Success: ", StringComparison.Ordinal) || l.Contains(" new state: ", StringComparison.Ordinal)
                || l.Contains(" installed for user: ", StringComparison.Ordinal)))
        {
            return PmResult.Success;
        }

        if (lines.FirstOrDefault(l => l.StartsWith("Failure [", StringComparison.Ordinal)) is { } failure)
        {
            var inner = failure["Failure [".Length..].TrimEnd(']');
            var colon = inner.IndexOf(':', StringComparison.Ordinal);
            return colon > 0
                ? new PmResult(false, inner[..colon].Trim(), inner[(colon + 1)..].Trim())
                : new PmResult(false, inner.Trim(), null);
        }

        // "java.lang.IllegalArgumentException: Unknown package: x" → the message after the exception type.
        if (lines.FirstOrDefault(l => !l.StartsWith("at ", StringComparison.Ordinal) && l.Contains("Exception: ", StringComparison.Ordinal)) is { } exception)
        {
            return new PmResult(false, null, exception[(exception.IndexOf("Exception: ", StringComparison.Ordinal) + "Exception: ".Length)..]);
        }

        return new PmResult(false, null, lines.FirstOrDefault());
    }

    /// <summary>Fills in sizes where diskstats knows the package.</summary>
    public static IReadOnlyList<AppPackage> WithSizes(IReadOnlyList<AppPackage> packages, IReadOnlyDictionary<string, AppSize> sizes)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(sizes);
        return [.. packages.Select(p => sizes.TryGetValue(p.PackageName, out var s)
            ? p with { AppBytes = s.AppBytes, DataBytes = s.DataBytes, CacheBytes = s.CacheBytes }
            : p)];
    }

    private static T[]? ReadArray<T>(string json, Func<JsonElement, T> read)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array ? [.. doc.RootElement.EnumerateArray().Select(read)] : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>"a=1 b=true c=x" → entries. Values here never contain spaces.</summary>
    private static void ReadTokens(string text, Dictionary<string, string> into)
    {
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = token.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                into.TryAdd(token[..eq], token[(eq + 1)..]);
            }
        }
    }

    private sealed class Block(string name)
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> User { get; } = new(StringComparer.Ordinal);

        public bool InUser { get; set; }

        public bool SeenUser { get; set; }

        /// <summary>Versioned code libraries (e.g. Trichrome for Chrome): not apps, <c>pm list packages</c> hides them too.</summary>
        public bool IsStaticLibrary { get; set; }

        public AppPackage? ToPackage(bool includeRemoved)
        {
            // No line for this user: not there for this user.
            if (IsStaticLibrary || !SeenUser || !User.TryGetValue("installed", out var installed))
            {
                return null;
            }

            var flags = Values.TryGetValue("pkgFlags", out var f) ? f : Values.GetValueOrDefault("flags") ?? "";
            var isSystem = HasFlag(flags, "SYSTEM");

            // installed=false: removed for this user (pm uninstall --user). Only a system app can come back from
            // here; a user app with installed=false belongs to another user or the work profile.
            var removed = installed != "true";
            if (removed && !(includeRemoved && isSystem))
            {
                return null;
            }

            return new AppPackage
            {
                PackageName = name,
                VersionName = Text("versionName"),
                VersionCode = long.TryParse(Values.GetValueOrDefault("versionCode"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var vc) ? vc : null,
                MinSdk = Int(Values, "minSdk"),
                TargetSdk = Int(Values, "targetSdk"),
                IsSystem = isSystem,
                IsRemoved = removed,
                IsUpdatedSystem = HasFlag(flags, "UPDATED_SYSTEM_APP"),
                EnabledState = Int(User, "enabled") is { } e && Enum.IsDefined((AppEnabledState)e) ? (AppEnabledState)e : AppEnabledState.Default,
                FirstInstallTime = Date(User.GetValueOrDefault("firstInstallTime")),
                LastUpdateTime = Date(Values.GetValueOrDefault("lastUpdateTime")),
                InstallerPackageName = Text("installerPackageName"),
                Splits = Values.TryGetValue("splits", out var s) ? [.. s.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [],
            };
        }

        private string? Text(string key) => Values.TryGetValue(key, out var v) && v.Length > 0 && v != "null" ? v : null;

        private static int? Int(Dictionary<string, string> values, string key)
            => int.TryParse(values.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;

        private static bool HasFlag(string flags, string flag)
            => flags.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(flag, StringComparer.Ordinal);

        private static DateTime? Date(string? value)
            => DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }
}
