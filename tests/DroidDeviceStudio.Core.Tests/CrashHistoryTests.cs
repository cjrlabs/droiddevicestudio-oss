using DroidDeviceStudio.Core.Diagnostics;

namespace DroidDeviceStudio.Core.Tests;

public class CrashHistoryTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0);

    private static CrashRecord Crash(string process, DateTime time, string? cause = "java.lang.NullPointerException", CrashHint hint = CrashHint.NullReference, int index = 0)
        => new(time, "data_app_crash", index, CrashKind.AppCrash, process, cause, hint, "4.2.0");

    private static CrashRecord SystemRestart(DateTime time)
        => new(time, "system_server_crash", 0, CrashKind.SystemCrash, "system_server", "java.lang.RuntimeException", CrashHint.SystemRestart, null);

    [Fact]
    public void Merge_keeps_each_entry_once_newest_first()
    {
        var first = Crash("com.example.notes", Now.AddDays(-2));
        var history = CrashHistory.Empty.Merge([first], Now.AddDays(-3), Now);

        var again = history.Merge([first, Crash("com.example.notes", Now.AddHours(-1))], Now.AddDays(-2), Now);

        Assert.Equal(2, again.Records.Count);
        Assert.Equal(Now.AddHours(-1), again.Records[0].Time);
        Assert.Equal(Now.AddDays(-3), again.ObservedSince); // the oldest entry ever seen, not the current one
    }

    [Fact]
    public void Merge_keeps_two_entries_of_the_same_second_apart()
    {
        var time = Now.AddHours(-1);
        var history = CrashHistory.Empty.Merge([Crash("com.example.a", time, index: 0), Crash("com.example.b", time, index: 1)], time, Now);

        Assert.Equal(2, history.Records.Count);
    }

    [Fact]
    public void Merge_drops_what_is_older_than_30_days()
    {
        var history = CrashHistory.Empty.Merge([Crash("com.example.old", Now.AddDays(-31)), Crash("com.example.new", Now.AddDays(-1))], Now.AddDays(-40), Now);

        var record = Assert.Single(history.Records);
        Assert.Equal("com.example.new", record.Process);
        Assert.Equal(Now - CrashHistory.KeepFor, history.ObservedSince);
    }

    [Fact]
    public void Record_from_a_report_keeps_no_message()
    {
        var report = new CrashReport(Now, "data_app_crash", CrashKind.AppCrash, 2048, "Process: com.example.notes", 0) { Process = "com.example.notes" };
        var summary = new CrashSummary(CrashKind.AppCrash, "com.example.notes", "4.2.0", "java.lang.IllegalStateException", "/sdcard/Private/Max.jpg not found", null, CrashHint.None);

        var record = CrashRecord.From(report, summary);

        Assert.Equal("java.lang.IllegalStateException", record.Cause);
        Assert.True(record.IsSameEntry(report));
        Assert.DoesNotContain(typeof(CrashRecord).GetProperties(), p => p.Name == "Message");
    }

    [Fact]
    public void Record_without_content_uses_the_kind()
    {
        var report = new CrashReport(Now, "data_app_anr", CrashKind.AppNotResponding, 100, "", 0) { Process = "com.example.slow" };

        var record = CrashRecord.From(report, null);

        Assert.Equal("com.example.slow", record.Process);
        Assert.Null(record.Cause);
        Assert.Equal(CrashHint.MainThreadBlocked, record.Hint);
    }

    [Fact]
    public void Analysis_groups_by_app_most_frequent_first()
    {
        var history = new CrashHistory(Now.AddDays(-20),
        [
            Crash("com.example.notes", Now.AddDays(-1)),
            Crash("com.example.notes", Now.AddDays(-1).AddHours(-2)),
            Crash("com.example.notes", Now.AddDays(-5), "java.lang.OutOfMemoryError", CrashHint.OutOfMemory),
            Crash("com.example.game", Now.AddDays(-2), "SIGSEGV", CrashHint.NativeMemoryError),
            new(Now.AddDays(-3), "SYSTEM_BOOT", 0, CrashKind.SystemLog, null, null, CrashHint.None, null),
        ]);

        var overview = CrashAnalysis.Analyze(history, Now);

        Assert.Equal(4, overview.Problems);
        Assert.Equal(2, overview.Apps);
        Assert.Equal(Now.AddDays(-20), overview.Since);
        var notes = overview.Groups[0];
        Assert.Equal("com.example.notes", notes.Process);
        Assert.Equal(3, notes.Count);
        Assert.Equal(2, notes.Days);
        Assert.Equal(Now.AddDays(-1), notes.Last);
        Assert.Equal("java.lang.NullPointerException", notes.Cause);
        Assert.Equal(2, notes.SameCauseCount);
        Assert.True(notes.IsRepeated);
        Assert.Equal(CrashAdvice.UpdateApp, notes.Advice);

        var game = overview.Groups[1];
        Assert.False(game.IsRepeated);
        Assert.Equal(CrashAdvice.None, game.Advice); // once is chance
    }

    [Fact]
    public void Analysis_puts_system_problems_under_android_itself()
    {
        var history = new CrashHistory(Now.AddDays(-10), [SystemRestart(Now.AddDays(-1)), SystemRestart(Now.AddDays(-4))]);

        var overview = CrashAnalysis.Analyze(history, Now);

        var group = Assert.Single(overview.Groups);
        Assert.Null(group.Process);
        Assert.Equal(2, overview.SystemRestarts);
        Assert.Equal(0, overview.Apps);
        Assert.Equal(CrashAdvice.SystemUnstable, group.Advice);
    }

    [Theory]
    [InlineData(CrashHint.OutOfMemory, CrashAdvice.FreeMemory)]
    [InlineData(CrashHint.Permission, CrashAdvice.Permission)]
    [InlineData(CrashHint.MainThreadBlocked, CrashAdvice.Hangs)]
    [InlineData(CrashHint.Abort, CrashAdvice.UpdateApp)]
    public void Advice_follows_the_most_frequent_cause(CrashHint hint, CrashAdvice advice)
    {
        var history = new CrashHistory(Now.AddDays(-10), [Crash("com.example.app", Now.AddDays(-1), "X", hint), Crash("com.example.app", Now.AddDays(-2), "X", hint)]);

        Assert.Equal(advice, CrashAnalysis.Analyze(history, Now).Groups[0].Advice);
    }

    [Fact]
    public void Empty_history_has_no_problems()
    {
        var overview = CrashAnalysis.Analyze(CrashHistory.Empty, Now);

        Assert.Equal(0, overview.Problems);
        Assert.Empty(overview.Groups);
    }
}
