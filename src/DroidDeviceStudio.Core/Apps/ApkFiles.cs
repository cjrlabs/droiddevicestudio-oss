using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DroidDeviceStudio.Core.Apps;

public enum ApkFileKind
{
    Unsupported,

    /// <summary>A single APK.</summary>
    Apk,

    /// <summary>A zip with several APKs (base + splits): .apks (SAI, bundletool) or .xapk (APKPure, may carry OBB data).</summary>
    Bundle,
}

/// <summary>What a bundle contains: the APKs to install together and optional OBB game data for /sdcard/Android/obb.</summary>
public sealed record ApkBundleContent(IReadOnlyList<string> ApkEntries, IReadOnlyList<ObbEntry> ObbEntries);

/// <summary>An OBB file inside an XAPK and where it goes on the device (relative to /sdcard).</summary>
public sealed record ObbEntry(string EntryName, string DevicePath);

/// <summary>Why <c>pm install</c> refused, in categories the UI can explain.</summary>
public enum InstallProblem
{
    Unknown,

    /// <summary>A newer version is already installed.</summary>
    Downgrade,

    /// <summary>The installed app was signed by someone else (other store, modified APK).</summary>
    SignatureMismatch,

    InsufficientStorage,

    /// <summary>The app needs a newer Android.</summary>
    AndroidTooOld,

    /// <summary>The app targets an Android so old that this Android refuses it (Android 14+: targetSdk &lt; 23).</summary>
    AppTooOld,

    /// <summary>No code for this processor (e.g. an x86-only build).</summary>
    WrongProcessor,

    /// <summary>The device declined: Play Protect, "Install via USB" off (Xiaomi), a policy, or a prompt rejected on the phone.</summary>
    Blocked,

    /// <summary>The file is damaged or not an app.</summary>
    InvalidFile,

    /// <summary>Split APK without its base or required parts: the complete .apks/.xapk is needed.</summary>
    MissingSplit,
}

public static partial class ApkFiles
{
    /// <summary>File extensions the install dialog offers (without dot).</summary>
    public static IReadOnlyList<string> Extensions { get; } = ["apk", "apks", "xapk"];

    public static ApkFileKind Classify(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Path.GetExtension(path).ToUpperInvariant() switch
        {
            ".APK" => ApkFileKind.Apk,
            ".APKS" or ".XAPK" => ApkFileKind.Bundle,
            _ => ApkFileKind.Unsupported,
        };
    }

    /// <summary>
    /// Lists the APKs of a bundle (at any depth; bundletool puts them under "splits/") and the OBB files of an XAPK
    /// ("Android/obb/&lt;package&gt;/…"). Entry names are checked so a crafted zip can't place files elsewhere.
    /// </summary>
    public static ApkBundleContent Inspect(Stream zip)
    {
        ArgumentNullException.ThrowIfNull(zip);
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        var apks = new List<string>();
        var obbs = new List<ObbEntry>();
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/') || name.Contains("..", StringComparison.Ordinal))
            {
                continue;
            }

            if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            {
                apks.Add(entry.FullName);
            }
            else if (ObbPath().Match(name) is { Success: true } match)
            {
                obbs.Add(new ObbEntry(entry.FullName, $"Android/obb/{match.Groups[1].Value}/{match.Groups[2].Value}"));
            }
        }

        // Base first: pm doesn't care, but logs and progress read better.
        return new ApkBundleContent([.. apks.OrderBy(a => IsBase(a) ? 0 : 1)], obbs);

        static bool IsBase(string entry) => Path.GetFileNameWithoutExtension(entry) is "base" or "base-master";
    }

    /// <summary>"Success: created install session [1234]" → 1234.</summary>
    public static int? ParseSessionId(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var match = SessionId().Match(output);
        return match.Success && int.TryParse(match.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    public static InstallProblem Classify(PmResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var code = result.FailureCode ?? "";
        return code switch
        {
            "INSTALL_FAILED_VERSION_DOWNGRADE" => InstallProblem.Downgrade,
            "INSTALL_FAILED_UPDATE_INCOMPATIBLE" or "INSTALL_FAILED_SHARED_USER_INCOMPATIBLE"
                or "INSTALL_PARSE_FAILED_INCONSISTENT_CERTIFICATES" => InstallProblem.SignatureMismatch,
            "INSTALL_FAILED_INSUFFICIENT_STORAGE" or "INSTALL_FAILED_MEDIA_UNAVAILABLE" => InstallProblem.InsufficientStorage,
            "INSTALL_FAILED_OLDER_SDK" => InstallProblem.AndroidTooOld,
            "INSTALL_FAILED_DEPRECATED_SDK_VERSION" => InstallProblem.AppTooOld,
            "INSTALL_FAILED_NO_MATCHING_ABIS" or "INSTALL_FAILED_CPU_ABI_INCOMPATIBLE" => InstallProblem.WrongProcessor,
            "INSTALL_FAILED_USER_RESTRICTED" or "INSTALL_FAILED_ABORTED" or "INSTALL_FAILED_VERIFICATION_FAILURE"
                or "INSTALL_FAILED_VERIFICATION_TIMEOUT" or "INSTALL_FAILED_REJECTED_BY_BUILD_TYPE" => InstallProblem.Blocked,
            "INSTALL_FAILED_MISSING_SPLIT" => InstallProblem.MissingSplit,
            "INSTALL_FAILED_INVALID_APK" when result.Message?.Contains("split", StringComparison.OrdinalIgnoreCase) == true => InstallProblem.MissingSplit,
            "INSTALL_FAILED_INVALID_APK" => InstallProblem.InvalidFile,
            _ when code.StartsWith("INSTALL_PARSE_FAILED_", StringComparison.Ordinal) => InstallProblem.InvalidFile,
            _ => InstallProblem.Unknown,
        };
    }

    [GeneratedRegex(@"^Android/obb/([A-Za-z0-9_.]+)/([^/]+\.obb)$", RegexOptions.IgnoreCase)]
    private static partial Regex ObbPath();

    [GeneratedRegex(@"session \[(\d+)\]")]
    private static partial Regex SessionId();
}
