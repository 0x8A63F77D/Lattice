using System.Text.Json;
using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class MeasurementProtocolTests
{
    private static RunMeasurements Fixture() => JsonSerializer.Deserialize<RunMeasurements>(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "fixtures", "perf", "result-runs.json")), JsonOptions)!;

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    public void Invalid_identity_is_rejected_for_each_run(bool startup, int defect)
    {
        var runs = Fixture();
        void Reject(Func<RunIdentity, RunIdentity> change) => Assert.Throws<InvalidDataException>(() =>
            RunMeasurements.Create(startup ? runs.Startup with { Run = change(runs.Startup.Run) } : runs.Startup,
                startup ? runs.SteadyState : runs.SteadyState with { Run = change(runs.SteadyState.Run) }));
        Reject(r => defect switch
        {
            0 => r with { ProcessId = 0 },
            1 => r with { ProcessId = -1 },
            2 => r with { EndedUtc = r.StartedUtc.AddTicks(-1) },
            _ => r with { Protocol = startup ? MeasurementProtocol.SteadyState : MeasurementProtocol.Startup },
        });
    }

    [Fact]
    public void Reused_pid_with_disjoint_intervals_is_accepted_but_overlap_is_rejected()
    {
        var runs = Fixture();
        var reused = runs.SteadyState with { Run = runs.SteadyState.Run with { ProcessId = runs.Startup.Run.ProcessId } };
        Assert.NotNull(RunMeasurements.Create(runs.Startup, reused));
        Assert.Throws<InvalidDataException>(() => RunMeasurements.Create(runs.Startup,
            reused with { Run = reused.Run with { StartedUtc = runs.Startup.Run.EndedUtc.AddTicks(-1) } }));
    }

    [Fact]
    public void Distinct_pids_allow_small_clock_step_but_reject_real_overlap()
    {
        var runs = Fixture();
        Assert.NotNull(RunMeasurements.Create(runs.Startup, runs.SteadyState with
            { Run = runs.SteadyState.Run with { StartedUtc = runs.Startup.Run.EndedUtc.AddMilliseconds(-1) } }));
        Assert.Throws<InvalidDataException>(() => RunMeasurements.Create(runs.Startup, runs.SteadyState with
            { Run = runs.SteadyState.Run with { StartedUtc = runs.Startup.Run.EndedUtc.AddSeconds(-2) } }));
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    [Theory]
    [InlineData("screening", 120, null)]
    [InlineData("full", 600, 3600)]
    public void Protocol_uses_a_short_event_stopped_startup_then_a_fresh_polling_run(string mode, int seconds, int? hour)
    {
        var protocol = MeasurementProtocol.ForMode(mode);
        Assert.Equal(30, protocol.WarmupSeconds);
        Assert.Equal(seconds, protocol.PollingSeconds);
        Assert.Equal(hour, protocol.MemoryAtSeconds);
        string[] args = MeasurementProtocol.StartupArguments("app", "startup.nettrace", 1);
        int index = Array.IndexOf(args, "--stopping-event-event-name");
        Assert.True(index >= 0);
        Assert.Equal("TasksGridFirstPopulated", args[index + 1]);
        Assert.Equal("ShellFirstFrame", MeasurementProtocol.StartupArguments("app", "trace", 0)[index + 1]);
        Assert.Contains("Lattice-Startup:0xffffffffffffffff:4", args);
        Assert.DoesNotContain("System.Runtime", string.Join(" ", args));
        Assert.Equal(new[] { "--", "app" }, args.TakeLast(2));
    }

    [Fact]
    public void Fixture_keeps_counters_on_the_steady_state_process_and_distinct_startup_provenance()
    {
        string fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "perf", "result-runs.json"));
        var runs = JsonSerializer.Deserialize<RunMeasurements>(fixture, JsonOptions)!;
        var validated = RunMeasurements.Create(runs.Startup, runs.SteadyState);
        Assert.Equal(101, validated.Startup.Run.ProcessId);
        Assert.Equal(202, validated.SteadyState.Run.ProcessId);
        Assert.Equal(MeasurementProtocol.Startup, validated.Startup.Run.Protocol);
        Assert.Equal(MeasurementProtocol.SteadyState, validated.SteadyState.Run.Protocol);
        Assert.Equal(1250, validated.Startup.Measurements.ShellFirstFrameMs);
        Assert.Equal(1800, validated.Startup.Measurements.TasksGridFirstPopulatedMs);
        Assert.Equal(2, validated.SteadyState.Counters["GC Heap Size (MB)"].Samples);
        Assert.Equal(30, validated.SteadyState.AfterWarmup.SecondsFromStart);
        Assert.Equal(150, validated.SteadyState.PollingEnd.SecondsFromStart);
        Assert.Null(validated.SteadyState.AfterOneHour);
        Assert.NotNull(RunMeasurements.Create(runs.Startup,
            runs.SteadyState with { Run = runs.SteadyState.Run with { ProcessId = 101 } }));
        Assert.Throws<InvalidDataException>(() => RunMeasurements.Create(runs.Startup,
            runs.SteadyState with { Run = runs.SteadyState.Run with { StartedUtc = runs.Startup.Run.StartedUtc } }));
        Assert.Equal(JsonSerializer.Serialize(runs, JsonOptions), JsonSerializer.Serialize(validated, JsonOptions));
    }
}
