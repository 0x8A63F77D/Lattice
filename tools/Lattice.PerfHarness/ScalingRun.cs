using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Lattice.FakeDaemon;

namespace Lattice.PerfHarness;

public sealed record ScalingPoint(int Hosts, int Tasks, int GetStateBytes, int GetStateElements,
    long WorkingSetBytes, long PrivateBytes, double GcHeapMaxMb, double AllocatedBytes,
    int CounterSamples, double ObservedPollingSeconds, string ResultFile);
public sealed record TaskScalingFit(int Hosts, ScalingSlope? WorkingSetBytesPer1000Tasks, ScalingSlope? GcHeapMbPer1000Tasks);
public sealed record HostScalingFit(int Tasks, ScalingSlope? WorkingSetBytesPerHost, ScalingSlope? GcHeapMbPerHost);

internal static class ScalingRun
{
    public static async Task RunAsync(RunOptions options, IReadOnlyList<int> hostCounts, CancellationToken ct)
    {
        var plan = ScalingMeasurements.Plan(options.Load, hostCounts);
        if (Directory.Exists(options.OutputDirectory) && Directory.EnumerateFileSystemEntries(options.OutputDirectory).Any())
            throw new IOException("Scaling output directory must be empty.");
        Directory.CreateDirectory(options.OutputDirectory);
        var points = new List<ScalingPoint>();
        var failures = new List<string>();
        foreach (var (hosts, tasks) in plan)
        {
            string load = tasks.ToString(CultureInfo.InvariantCulture);
            string folder = $"hosts-{hosts}-tasks-{tasks}";
            Console.WriteLine($"Scaling point: {hosts} host(s), {tasks} tasks per host; 10 s warmup + 30 s counters.");
            try
            {
                SteadyStateRunResult run = await MeasurementRun.RunAsync(options with
                {
                    Hosts = hosts, Load = load, Mode = "scaling-point",
                    OutputDirectory = Path.Combine(options.OutputDirectory, folder),
                }, ct);
                var heap = run.Counters.Single(p => p.Key.StartsWith("GC Heap Size (", StringComparison.Ordinal)).Value;
                var allocation = run.Counters.Single(p => p.Key.StartsWith("Allocation Rate (", StringComparison.Ordinal)).Value;
                Workload workload = Workload.Create(load);
                points.Add(new(hosts, tasks, Encoding.UTF8.GetByteCount(workload.State),
                    XElement.Parse(workload.State).Descendants().Count(), run.PollingEnd.WorkingSetBytes,
                    run.PollingEnd.PrivateBytes, heap.Max, allocation.Sum, heap.Samples, run.ObservedPollingSeconds,
                    folder + "/result.json"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"{folder}: {ex}");
                // A failed cleanup may leave a writer/journal. Do not launch again.
                break;
            }
        }
        var summary = new
        {
            schemaVersion = 1, dateUtc = DateTimeOffset.UtcNow,
            protocol = "Direct steady-state launches; no startup trace; 10 s polling warmup then 30 s EventCounters at 1 s intervals. Single observations per point, ordered by host count/task count; no forced GC. Slopes are exploratory OLS, not causal estimates.",
            initialGetStatePeak = new { gcHeapMaxMb = (double?)null, allocatedBytes = (double?)null,
                status = "无法稳定采集：首次连接/get_state 先于 counters 附加；本轮未记录该区间，稳态 GC max 不能冒充解析峰值。" },
            points, failures,
            taskScaling = points.GroupBy(p => p.Hosts).Select(g => new TaskScalingFit(g.Key,
                ScalingMeasurements.Fit(g.Select(p => new ScalingSample(p.Tasks, p.WorkingSetBytes)).ToArray(), 1000),
                ScalingMeasurements.Fit(g.Select(p => new ScalingSample(p.Tasks, p.GcHeapMaxMb)).ToArray(), 1000))),
            hostScaling = points.GroupBy(p => p.Tasks).Select(g => new HostScalingFit(g.Key,
                ScalingMeasurements.Fit(g.Select(p => new ScalingSample(p.Hosts, p.WorkingSetBytes)).ToArray(), 1),
                ScalingMeasurements.Fit(g.Select(p => new ScalingSample(p.Hosts, p.GcHeapMaxMb)).ToArray(), 1))),
        };
        string path = Path.Combine(options.OutputDirectory, "scaling-summary.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(summary, new JsonSerializerOptions
            { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }), ct);
        Console.WriteLine($"Wrote {path}");
        if (failures.Count > 0) throw new IOException("Scaling stopped after a failed point; see scaling-summary.json and point logs.");
    }
}
