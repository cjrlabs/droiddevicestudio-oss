using DroidDeviceStudio.Core.Diagnostics;

namespace DroidDeviceStudio.Core.Tests;

/// <summary>Synthetic samples in the format of Android 16 (real crash reports contain personal data).</summary>
public class DiagnosticsTests
{
    private const string Listing = """
        Drop box contents: 5 entries
        Max entries: 1000
        Low priority tags: {data_app_wtf, keymaster}

        2026-11-23 08:52:32 storage_trim (text, 25 bytes)
            unknown 19369984 33397553
        2026-11-23 10:00:01 data_app_crash (text, 2048 bytes)
            Process: com.example.notes
            Package: com.example.notes v42 (4.2.0)
        2026-11-23 10:00:01 data_app_anr (text, 4096 bytes)
            Process: com.example.notes
        2026-11-23 10:05:00 SYSTEM_TOMBSTONE (compressed text, 9000 bytes)
            *** *** *** *** *** *** *** *** *** *** *** *** *** *** *** ***
            pid: 1234, tid: 1240, name: RenderThread  >>> com.example.game <<<
        2026-11-23 10:06:00 SYSTEM_LAST_KMSG_0_20261123_110530_NP (compressed text, 12295 bytes)
        """;

    [Fact]
    public void Lists_only_problems_newest_first()
    {
        var reports = DropBox.ParseList(Listing);

        Assert.Equal(["SYSTEM_LAST_KMSG_0_20261123_110530_NP", "SYSTEM_TOMBSTONE", "data_app_anr", "data_app_crash"], reports.Select(r => r.Tag));
        Assert.Equal(CrashKind.SystemLog, reports[0].Kind);
        Assert.Equal("com.example.game", reports[1].Process);
        Assert.Equal(CrashKind.NativeCrash, reports[1].Kind);
        Assert.Equal(1, reports[2].Index);
        Assert.Equal(0, reports[3].Index);
        Assert.Equal("com.example.notes", reports[3].Process);
        Assert.Equal(2048, reports[3].Size);
    }

    [Fact]
    public void Extracts_the_entry_with_the_same_time_and_index()
    {
        const string print = """
            Drop box contents: 5 entries
            Searching for: 2026-11-23 10:00:01

            ========================================
            2026-11-23 10:00:01 data_app_crash (text, 2048 bytes)
            Process: com.example.notes
            FIRST

            ========================================
            2026-11-23 10:00:01 data_app_anr (text, 4096 bytes)
            Process: com.example.notes
            SECOND
            """;
        var anr = DropBox.ParseList(Listing).Single(r => r.Tag == "data_app_anr");

        var content = DropBox.ExtractEntry(print, anr);

        Assert.NotNull(content);
        Assert.Contains("SECOND", content, StringComparison.Ordinal);
        Assert.DoesNotContain("FIRST", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Summarizes_an_app_crash()
    {
        const string content = """
            Process: com.example.notes
            Package: com.example.notes v42 (4.2.0)
            Build: samsung/b4qxeea/b4q:16/BP2A/F721BXXS:user/release-keys

            java.lang.NullPointerException: Attempt to invoke virtual method on a null object reference
            	at com.example.notes.MainActivity.onCreate(MainActivity.kt:12)
            """;

        var summary = DropBox.Summarize(CrashKind.AppCrash, content);

        Assert.Equal("com.example.notes", summary.Process);
        Assert.Equal("4.2.0", summary.AppVersion);
        Assert.Equal("java.lang.NullPointerException", summary.Exception);
        Assert.StartsWith("Attempt to invoke", summary.Message, StringComparison.Ordinal);
        Assert.Equal(CrashHint.NullReference, summary.Hint);
    }

    [Fact]
    public void Summarizes_a_tombstone()
    {
        const string content = """
            pid: 1234, tid: 1240, name: RenderThread  >>> com.example.game <<<
            signal 11 (SIGSEGV), code 1 (SEGV_MAPERR), fault addr 0x0
            """;

        var summary = DropBox.Summarize(CrashKind.NativeCrash, content);

        Assert.Equal("com.example.game", summary.Process);
        Assert.Equal("SIGSEGV", summary.Signal);
        Assert.Equal(CrashHint.NativeMemoryError, summary.Hint);
    }

    [Fact]
    public void Anr_hint_is_main_thread_blocked()
        => Assert.Equal(CrashHint.MainThreadBlocked, DropBox.Summarize(CrashKind.AppNotResponding, "Process: x\nSubject: Input dispatching timed out").Hint);

    [Theory]
    [InlineData("data_app_crash", CrashKind.AppCrash)]
    [InlineData("SYSTEM_TOMBSTONE_PROTO_WITH_HEADERS", CrashKind.NativeCrash)]
    [InlineData("system_server_watchdog", CrashKind.SystemCrash)]
    [InlineData("clockpackage", null)]
    [InlineData("data_app_wtf", null)]
    public void Tag_kinds(string tag, CrashKind? kind) => Assert.Equal(kind, DropBox.KindOf(tag));

    [Fact]
    public void Parses_threadtime_lines()
    {
        var entry = Logcat.Parse("11-23 11:04:38.097  1234  5678 E AndroidRuntime: FATAL EXCEPTION: main", 2026);

        Assert.Equal(new DateTime(2026, 11, 23, 11, 4, 38, 97), entry.Time);
        Assert.Equal(1234, entry.Pid);
        Assert.Equal(5678, entry.Tid);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("AndroidRuntime", entry.Tag);
        Assert.Equal("FATAL EXCEPTION: main", entry.Message);
        Assert.True(entry.IsProblem);
    }

    [Fact]
    public void Tag_padding_and_colons_in_messages()
    {
        var entry = Logcat.Parse("11-23 11:04:38.097   100   101 W Tag     : a: b", 2026);

        Assert.Equal("Tag", entry.Tag);
        Assert.Equal("a: b", entry.Message);
        Assert.Equal(LogLevel.Warning, entry.Level);
    }

    [Fact]
    public void Dividers_are_kept_as_info()
    {
        var entry = Logcat.Parse("--------- beginning of crash", 2026);

        Assert.Null(entry.Time);
        Assert.Equal("--------- beginning of crash", entry.Message);
        Assert.False(entry.IsProblem);
    }
}
