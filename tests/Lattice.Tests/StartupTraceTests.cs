using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class StartupTraceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Configured_stop_captures_both_individual_timestamps_in_either_order(bool tasksFirst)
    {
        // Model the collector stopping at the first matching event, including that event.
        // No scheduling or elapsed-time assumption: the input order is explicit.
        (string Name, StartupTraceEvent Data) shell = ("ShellFirstFrame", new(1, tasksFirst ? 20 : 10));
        (string Name, StartupTraceEvent Data) tasks = ("TasksGridFirstPopulated", new(2, tasksFirst ? 10 : 20));
        (string Name, StartupTraceEvent Data)[] sequence =
            [tasksFirst ? tasks : shell, tasksFirst ? shell : tasks, ("StartupSettled", new(3, 30))];
        string[] args = MeasurementProtocol.StartupArguments("app", "trace", 1);
        string stop = args[Array.IndexOf(args, "--stopping-event-event-name") + 1];
        int stopIndex = Array.FindIndex(sequence, e => e.Name == stop);
        Assert.True(stopIndex >= 0);
        var measured = StartupTrace.Read(sequence.Take(stopIndex + 1).Select(e => e.Data), 1);
        Assert.Equal(shell.Data.Milliseconds, measured.ShellFirstFrameMs);
        Assert.Equal(tasks.Data.Milliseconds, measured.TasksGridFirstPopulatedMs);
    }

    public static IEnumerable<object[]> InvalidTraces()
    {
        yield return [new StartupTraceEvent[] { new(2, 10), new(3, 30) }]; // Missing shell.
        yield return [new StartupTraceEvent[] { new(1, 10), new(3, 30) }]; // Missing tasks.
        yield return [new StartupTraceEvent[] { new(1, 10), new(2, 20) }]; // Missing settled.
        yield return [new StartupTraceEvent[] { new(1, 10), new(1, 10), new(2, 20), new(3, 30) }];
        yield return [new StartupTraceEvent[] { new(1, 10), new(2, 20), new(2, 20), new(3, 30) }];
        yield return [new StartupTraceEvent[] { new(1, 10), new(2, 20), new(3, 30), new(3, 30) }];
        yield return [new StartupTraceEvent[] { new(1, 10), new(2, 20), new(3, 15) }]; // Timestamp precedes tasks.
        yield return [new StartupTraceEvent[] { new(2, 10), new(1, 20), new(3, 15) }]; // Timestamp precedes shell.
        yield return [new StartupTraceEvent[] { new(3, 20), new(1, 20), new(2, 20) }]; // Equal clocks, wrong order.
        yield return [new StartupTraceEvent[] { new(1, -1), new(2, 20), new(3, 30) }];
        yield return [new StartupTraceEvent[] { new(1, 10), new(2, -1), new(3, 30) }];
    }

    [Theory]
    [MemberData(nameof(InvalidTraces))]
    public void Incomplete_duplicate_or_misordered_events_are_rejected(object events) =>
        Assert.Throws<InvalidDataException>(() => StartupTrace.Read((StartupTraceEvent[])events, 1));

    [Fact]
    public void Zero_hosts_still_stop_on_shell_without_tasks_or_settled()
    {
        Assert.Equal(new StartupMeasurements(10, null), StartupTrace.Read([new(1, 10)], 0));
        Assert.Throws<InvalidDataException>(() => StartupTrace.Read([new(1, 10), new(2, 20), new(3, 30)], 0));
        Assert.Throws<InvalidDataException>(() => StartupTrace.Read([new(1, 10), new(3, 30)], 0));
    }

    [Fact]
    public void Equal_timestamp_resolution_is_valid_when_settled_follows_both_events() =>
        Assert.Equal(new StartupMeasurements(10, 10), StartupTrace.Read([new(2, 10), new(1, 10), new(3, 10)], 1));
}
