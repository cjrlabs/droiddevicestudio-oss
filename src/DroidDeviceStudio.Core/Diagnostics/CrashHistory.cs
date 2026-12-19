namespace DroidDeviceStudio.Core.Diagnostics;

/// <summary>
/// One problem as the PC keeps it. Android drops DropBox entries after about three days, so the app collects them
/// whenever a device is connected. Only what the overview needs: no messages or stack traces (they can contain
/// personal data such as file names).
/// </summary>
/// <param name="Cause">Exception type ("java.lang.OutOfMemoryError") or signal ("SIGSEGV"); null if unknown.</param>
public sealed record CrashRecord(DateTime Time, string Tag, int Index, CrashKind Kind, string? Process, string? Cause, CrashHint Hint, string? AppVersion)
{
    public static CrashRecord From(CrashReport report, CrashSummary? summary)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new CrashRecord(report.Time, report.Tag, report.Index, report.Kind, summary?.Process ?? report.Process,
            summary?.Exception ?? summary?.Signal, summary?.Hint ?? HintOf(report.Kind), summary?.AppVersion);
    }

    /// <summary>The same DropBox entry (it stays listed until Android drops it).</summary>
    public bool IsSameEntry(CrashReport report) => report is not null && report.Time == Time && report.Index == Index && report.Tag == Tag;

    private static CrashHint HintOf(CrashKind kind) => kind switch
    {
        CrashKind.AppNotResponding => CrashHint.MainThreadBlocked,
        CrashKind.SystemCrash => CrashHint.SystemRestart,
        _ => CrashHint.None,
    };
}

/// <summary>What the PC knows about one device's problems.</summary>
/// <param name="ObservedSince">Oldest DropBox entry ever seen (of any kind): the overview covers the time from then on.</param>
public sealed record CrashHistory(DateTime? ObservedSince, IReadOnlyList<CrashRecord> Records)
{
    public static readonly CrashHistory Empty = new(null, []);

    /// <summary>How long the PC keeps problems.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    /// <summary>Adds new problems, drops what is older than <see cref="KeepFor"/>; newest first.</summary>
    public CrashHistory Merge(IEnumerable<CrashRecord> added, DateTime? oldestListed, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(added);
        var cutoff = now - KeepFor;
        var records = Records.Concat(added)
            .DistinctBy(r => (r.Time, r.Index, r.Tag))
            .Where(r => r.Time >= cutoff)
            .OrderByDescending(r => r.Time)
            .ThenByDescending(r => r.Index)
            .ToList();

        DateTime? since = (ObservedSince, oldestListed) switch
        {
            ({ } a, { } b) => a < b ? a : b,
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => null,
        };

        return new CrashHistory(since is { } s && s < cutoff ? cutoff : since, records);
    }
}

/// <summary>Plain-language advice for a group; texts live in the app resources.</summary>
public enum CrashAdvice
{
    /// <summary>Happened once: nothing to do.</summary>
    None,

    /// <summary>The same app crashes again and again: update it, then clear its cache, then reinstall.</summary>
    UpdateApp,

    /// <summary>Runs out of memory: close apps, free storage, restart.</summary>
    FreeMemory,

    /// <summary>Keeps hanging: update, restart the phone.</summary>
    Hangs,

    /// <summary>Lacks a permission: check the app's permissions.</summary>
    Permission,

    /// <summary>Android itself restarted more than once: update the system; if it goes on, it can be the hardware.</summary>
    SystemUnstable,
}

/// <summary>All problems of one app (or of Android itself) in the period.</summary>
/// <param name="Process">Package or process name; null for Android itself, empty when the report names none.</param>
/// <param name="Cause">The most frequent cause, if one was read.</param>
/// <param name="SameCauseCount">How often that cause occurred.</param>
public sealed record CrashGroup(
    string? Process,
    CrashKind Kind,
    int Count,
    int Days,
    DateTime Last,
    string? Cause,
    int SameCauseCount,
    CrashHint Hint,
    string? AppVersion,
    CrashAdvice Advice)
{
    /// <summary>The same cause at least twice: worth a hint (never a diagnosis).</summary>
    public bool IsRepeated => SameCauseCount >= 2;
}

/// <summary>The overview: problems per app, the most frequent first.</summary>
public sealed record CrashOverview(DateTime? Since, int Problems, int SystemRestarts, IReadOnlyList<CrashGroup> Groups)
{
    public int Apps => Groups.Count(g => g.Process is not null);
}

public static class CrashAnalysis
{
    /// <summary>Groups the problems of the last <see cref="CrashHistory.KeepFor"/> by app.</summary>
    public static CrashOverview Analyze(CrashHistory history, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(history);
        var cutoff = now - CrashHistory.KeepFor;
        var problems = history.Records.Where(r => r.Kind != CrashKind.SystemLog && r.Time >= cutoff).ToList();

        var groups = problems
            .GroupBy(r => r.Kind == CrashKind.SystemCrash ? null : r.Process ?? "", StringComparer.Ordinal)
            .Select(Group)
            .OrderByDescending(g => g.Count)
            .ThenByDescending(g => g.Last)
            .ToList();

        return new CrashOverview(history.ObservedSince, problems.Count, problems.Count(r => r.Kind == CrashKind.SystemCrash), groups);
    }

    private static CrashGroup Group(IGrouping<string?, CrashRecord> records)
    {
        var list = records.OrderByDescending(r => r.Time).ToList();
        var kind = list.GroupBy(r => r.Kind).OrderByDescending(k => k.Count()).ThenBy(k => k.Key).First().Key;
        var cause = list.Where(r => r.Cause is not null).GroupBy(r => r.Cause!, StringComparer.Ordinal)
            .OrderByDescending(c => c.Count()).ThenByDescending(c => c.Max(r => r.Time)).FirstOrDefault();
        var hint = cause?.First().Hint ?? list.GroupBy(r => r.Hint).OrderByDescending(h => h.Count()).First().Key;
        var group = new CrashGroup(
            records.Key,
            kind,
            list.Count,
            list.Select(r => r.Time.Date).Distinct().Count(),
            list[0].Time,
            cause?.Key,
            cause?.Count() ?? 0,
            hint,
            list.Select(r => r.AppVersion).FirstOrDefault(v => v is not null),
            CrashAdvice.None);
        return group with { Advice = AdviceFor(group) };
    }

    /// <summary>Once is chance; advice only for what keeps happening.</summary>
    private static CrashAdvice AdviceFor(CrashGroup group)
    {
        if (group.Count < 2)
        {
            return CrashAdvice.None;
        }

        if (group.Process is null)
        {
            return CrashAdvice.SystemUnstable;
        }

        return group.Hint switch
        {
            CrashHint.OutOfMemory => CrashAdvice.FreeMemory,
            CrashHint.Permission => CrashAdvice.Permission,
            CrashHint.MainThreadBlocked => CrashAdvice.Hangs,
            _ => CrashAdvice.UpdateApp,
        };
    }
}
