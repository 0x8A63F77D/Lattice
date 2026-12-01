namespace Lattice.PerfHarness;

public sealed record MeasurementProtocol(int WarmupSeconds, int PollingSeconds, int? MemoryAtSeconds)
{
    public const string Startup = "startup-v3: separate launch by dotnet-trace; only Lattice-Startup; stop at StartupSettled after both milestones (ShellFirstFrame for zero hosts); OS process creation timestamps include diagnostic handshake/suspension; relative comparisons with identical tools only.";
    public const string SteadyState = "steady-state-v2: fresh direct apphost launch; no startup trace/provider; Process memory/CPU sampling each second; 30 s polling warmup, not idle; dotnet-counters EventCounters/System.Runtime attachment adds unquantified overhead; visible Tasks page.";
    public const string Drain = "drain-v2: direct apphost, visible Tasks page, 30 s warmup + 60 s active counters; 120 s limit for all producers to park after publication, 600 s for a same-priority UI fence, 60 s quiet in same PID; no forced GC.";
    public const string ScalingSteadyState = "scaling-steady-state-v1: fresh direct apphost launch; no startup trace/provider; 10 s polling warmup then 30 s EventCounters at 1 s intervals; visible Tasks page; initial get_state peak unavailable.";

    public static MeasurementProtocol ForMode(string mode) => mode switch
    {
        "screening" => new(30, 120, null),
        "full" => new(30, 600, 3600),
        "drain" => new(30, 60, null),
        "scaling-point" => new(10, 30, null),
        _ => throw new ArgumentException("Mode must be screening, full, drain or an internal scaling-point.", nameof(mode)),
    };

    public static string[] StartupArguments(string executable, string tracePath, int hosts) =>
    [
        "dotnet-trace", "collect", "--providers", "Lattice-Startup:0xffffffffffffffff:4",
        "--rundown", "false", "--buffersize", "16", "--duration", "00:00:01:00",
        "--stopping-event-provider-name", "Lattice-Startup", "--stopping-event-event-name",
        hosts == 0 ? "ShellFirstFrame" : "StartupSettled",
        "--show-child-io", "--output", tracePath, "--", executable,
    ];
}

public sealed record MemorySample(double SecondsFromStart, long WorkingSetBytes, long PrivateBytes);
public sealed record RunIdentity(int ProcessId, DateTimeOffset StartedUtc, DateTimeOffset EndedUtc, string Protocol);
public sealed record StartupRunResult(RunIdentity Run, StartupMeasurements Measurements);
public sealed record SteadyStateRunResult(RunIdentity Run, int WarmupSeconds, int ConfiguredPollingSeconds,
    double ObservedPollingSeconds, MemorySample AfterWarmup, MemorySample PollingEnd, MemorySample? AfterOneHour,
    double ProcessCpuSeconds, double ProcessCpuPercentOfMachine, Dictionary<string, CounterSummary> Counters);
public sealed record RunMeasurements(StartupRunResult Startup, SteadyStateRunResult SteadyState)
{
    public static RunMeasurements Create(StartupRunResult startup, SteadyStateRunResult steadyState)
    {
        Validate(startup.Run, MeasurementProtocol.Startup);
        Validate(steadyState.Run, MeasurementProtocol.SteadyState);
        // UTC can step backwards between two sequential launches. Allow at most
        // one second for distinct PIDs; never tolerate overlapping same-PID runs.
        bool overlap = startup.Run.StartedUtc <= steadyState.Run.EndedUtc
            && steadyState.Run.StartedUtc <= startup.Run.EndedUtc;
        if ((startup.Run.ProcessId == steadyState.Run.ProcessId && overlap)
            || startup.Run.EndedUtc - steadyState.Run.StartedUtc > TimeSpan.FromSeconds(1))
            throw new InvalidDataException("Startup and steady-state measurements must come from separate sequential processes.");
        return new(startup, steadyState);
    }

    private static void Validate(RunIdentity run, string protocol)
    {
        if (run.ProcessId <= 0 || run.EndedUtc < run.StartedUtc || run.Protocol != protocol)
            throw new InvalidDataException("Invalid run PID, start/end interval or measurement protocol.");
    }
}
