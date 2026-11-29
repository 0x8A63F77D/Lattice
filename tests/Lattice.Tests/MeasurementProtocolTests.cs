using System.Text.Json;
using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class MeasurementProtocolTests
{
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
        Assert.Throws<InvalidDataException>(() => RunMeasurements.Create(runs.Startup,
            runs.SteadyState with { Run = runs.SteadyState.Run with { ProcessId = 101 } }));
        Assert.Throws<InvalidDataException>(() => RunMeasurements.Create(runs.Startup,
            runs.SteadyState with { Run = runs.SteadyState.Run with { StartedUtc = runs.Startup.Run.StartedUtc } }));
        Assert.Equal(JsonSerializer.Serialize(runs, JsonOptions), JsonSerializer.Serialize(validated, JsonOptions));
    }
}
