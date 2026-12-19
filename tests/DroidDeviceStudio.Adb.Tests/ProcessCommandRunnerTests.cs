using System.Diagnostics;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Core.Commands;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.Adb.Tests;

public class ProcessCommandRunnerTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private readonly CommandLog _log = new();
    private readonly ListLogger<ProcessCommandRunner> _logger = new();

    private ProcessCommandRunner Runner => new(_log, _logger);

    [Fact]
    public async Task Captures_output_and_exit_code()
    {
        var result = await Runner.RunAsync(new CommandRequest(Cmd, ["/c", "echo hello & exit /b 3"]), TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ExitCode);
        Assert.False(result.Succeeded);
        Assert.Contains("hello", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Passes_extra_environment_variables()
    {
        var request = new CommandRequest(Cmd, ["/c", "echo %DDS_TEST_VALUE%"], Environment: new Dictionary<string, string> { ["DDS_TEST_VALUE"] = "C:/Program Files/adb.exe" });

        var result = await Runner.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal("C:/Program Files/adb.exe", result.Output.Trim());
    }

    [Fact]
    public async Task Close_window_first_still_stops_a_program_without_a_window()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var request = new CommandRequest(Cmd, ["/c", "ping -n 30 127.0.0.1 >nul"], CloseWindowFirst: true);

        var started = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Runner.RunAsync(request, cancel.Token));

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Records_every_run_in_the_command_log()
    {
        await Runner.RunAsync(new CommandRequest(Cmd, ["/c", "echo one"], Serial: "R58N12AB6Y"), TestContext.Current.CancellationToken);

        var record = Assert.Single(_log.GetEntries("R58N12AB6Y"));
        Assert.Equal(CommandKind.Process, record.Kind);
        Assert.Equal(0, record.ExitCode);
        Assert.Contains("one", record.Output, StringComparison.Ordinal);
        Assert.True(record.Succeeded);
    }

    [Fact]
    public async Task Log_file_gets_a_masked_serial_and_no_output()
    {
        await Runner.RunAsync(new CommandRequest(Cmd, ["/c", "echo secret-output", "-s", "R58N12AB6Y"], Serial: "R58N12AB6Y"), TestContext.Current.CancellationToken);

        var message = Assert.Single(_logger.Messages);
        Assert.DoesNotContain("R58N12AB6Y", message, StringComparison.Ordinal);
        Assert.Contains("R5…6Y", message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-output\r", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Returns_when_the_process_exits_even_if_a_child_keeps_the_pipe_open()
    {
        // Like "adb start-server": a background child inherits our stderr pipe and outlives the command.
        var stopwatch = Stopwatch.StartNew();
        var result = await Runner.RunAsync(
            new CommandRequest(Cmd, ["/c", "start /b ping -n 8 127.0.0.1 >nul & echo started"], Timeout: TimeSpan.FromSeconds(20)),
            TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("started", result.Output, StringComparison.Ordinal);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(4), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task Timeout_stops_the_process_and_is_recorded()
    {
        var request = new CommandRequest(Cmd, ["/c", "ping -n 30 127.0.0.1 >nul"], Timeout: TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAsync<CommandTimeoutException>(() => Runner.RunAsync(request, TestContext.Current.CancellationToken));

        var record = Assert.Single(_log.GetEntries());
        Assert.Null(record.ExitCode);
        Assert.StartsWith(nameof(CommandTimeoutException), record.Error, StringComparison.Ordinal);
        Assert.False(record.Succeeded);
    }

    [Fact]
    public async Task Cancellation_stops_the_process()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var request = new CommandRequest(Cmd, ["/c", "ping -n 30 127.0.0.1 >nul"]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Runner.RunAsync(request, cts.Token));
    }

    [Fact]
    public async Task Missing_executable_is_recorded_as_failure()
    {
        var request = new CommandRequest(@"C:\does-not-exist\adb.exe", ["version"]);

        await Assert.ThrowsAnyAsync<Exception>(() => Runner.RunAsync(request, TestContext.Current.CancellationToken));

        Assert.NotNull(Assert.Single(_log.GetEntries()).Error);
    }

    [Theory]
    [InlineData(new[] { "shell", "getprop" }, "adb.exe shell getprop")]
    [InlineData(new[] { "push", @"C:\Users\Jörg Müller\a b.txt" }, "adb.exe push \"C:\\Users\\Jörg Müller\\a b.txt\"")]
    [InlineData(new[] { "shell", "" }, "adb.exe shell \"\"")]
    public void Command_line_quotes_only_where_needed(string[] arguments, string expected)
        => Assert.Equal(expected, new CommandRequest(@"C:\tools\adb.exe", arguments).CommandLine);
}

internal sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Messages)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
