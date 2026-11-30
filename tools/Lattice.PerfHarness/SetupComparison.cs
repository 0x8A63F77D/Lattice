using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Lattice.PerfHarness;

internal sealed record SetupRepeat(string Id, string Result, string ExecutableSha256, string PublishManifestSha256,
    double FirstFrameMs, double? TasksPopulatedMs, long WarmWorkingSetBytes, long? WarmPrivateBytes,
    long EndWorkingSetBytes, long? EndPrivateBytes, long? HourWorkingSetBytes, long? HourPrivateBytes,
    double CpuPercentOfMachine, double HeapMeanMB, double AllocationMeanBytesPerSecond, double Gen0, double Gen1, double Gen2);

internal sealed class SetupRow(SetupDefinition setup, int plannedRepeats)
{
    public SetupDefinition Setup { get; } = setup;
    public int PlannedRepeats { get; } = plannedRepeats;
    public string Status { get; set; } = "pending";
    public string? Reason { get; set; }
    public int? ExitCode { get; set; }
    public CompilerPack? CompilerPack { get; set; }
    public string[]? CompilerProfiles { get; set; }
    public SetupArtifact? Artifact { get; set; }
    public List<SetupRepeat> Repeats { get; } = [];
}

public static class SetupComparison
{
    public static long? PrivateBytes(long? value) => value > 0 ? value : null;

    internal static SetupRepeat ReadRepeat(string id, string resultPath, string relativeResult,
        SetupArtifact artifact, SteadyStateRunResult steady)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(resultPath));
        var result = doc.RootElement;
        if (result.GetProperty("executableSha256").GetString() != artifact.ExecutableSha256)
            throw new InvalidDataException("Measured executable hash differs from the published executable.");
        var startup = result.GetProperty("startup").GetProperty("measurements").Deserialize<StartupMeasurements>(SetupEvidence.Json)!;
        var counters = steady.Counters;
        return new(id, relativeResult, artifact.ExecutableSha256, artifact.ManifestSha256, startup.ShellFirstFrameMs,
            startup.TasksGridFirstPopulatedMs, steady.AfterWarmup.WorkingSetBytes, PrivateBytes(steady.AfterWarmup.PrivateBytes),
            steady.PollingEnd.WorkingSetBytes, PrivateBytes(steady.PollingEnd.PrivateBytes), steady.AfterOneHour?.WorkingSetBytes,
            PrivateBytes(steady.AfterOneHour?.PrivateBytes), steady.ProcessCpuPercentOfMachine, counters["GC Heap Size (MB)"].Mean,
            counters["Allocation Rate (B / 1 sec)"].Mean, counters["Gen 0 GC Count (Count / 1 sec)"].Sum,
            counters["Gen 1 GC Count (Count / 1 sec)"].Sum, counters["Gen 2 GC Count (Count / 1 sec)"].Sum);
    }

    public static double Median(IEnumerable<double> samples)
    {
        double[] sorted = samples.Order().ToArray();
        if (sorted.Length == 0) throw new ArgumentException("Median needs at least one sample.");
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    internal static readonly string[] Limitations =
    [
        "The harness does not collect GC committed memory, first get_state parse peak or interactive UI operation latency.",
        "An unsupported zero private-memory reading is N/A. One-hour memory requires full mode.",
        "AOT/trim walkthroughs and cross-platform release validation are separate gates. Screening does not establish a release recommendation.",
        "Each median and observed range uses completed repeats of this run only. One repeat cannot estimate run-to-run noise.",
    ];

    internal static void WriteReport(string path, SetupOptions options, string commit, List<SetupRow> rows)
    {
        var md = new StringBuilder("# .NET 10 setup experiment\n\n")
            .AppendLine($"Product HEAD `{commit}` · {options.Rid} · {options.Hosts} hosts · {options.Load} · {options.Mode} · {options.Repeats} requested repeat(s).")
            .AppendLine().AppendLine("| Setup | Status | Repeats completed / planned | Apphost bytes | Published folder bytes | Detail |")
            .AppendLine("|---|---|---:|---:|---:|---|");
        foreach (var row in rows)
            md.AppendLine($"| {row.Setup.Id} · {row.Setup.Description} | {row.Status} | {row.Repeats.Count} / {row.PlannedRepeats} | {row.Artifact?.ExecutableBytes.ToString() ?? "—"} | {row.Artifact?.PublishDirectoryBytes.ToString() ?? "—"} | {row.Reason?.Replace("|", "/").ReplaceLineEndings(" ")} |");
        md.AppendLine().AppendLine("Median [min, max] by setup. Δ is the difference between median values and setup A in the same experiment.")
            .AppendLine().AppendLine("| Setup | Metric | n | Median [min, max] | Δ vs A |")
            .AppendLine("|---|---|---:|---:|---:|");
        var metrics = new (string Label, Func<SetupRepeat, double?> Read)[]
        {
            ("First frame (ms)", r => r.FirstFrameMs), ("Tasks populated (ms)", r => r.TasksPopulatedMs),
            ("Warm working set (MiB)", r => r.WarmWorkingSetBytes / 1048576d), ("Warm private (MiB)", r => r.WarmPrivateBytes / 1048576d),
            ("End working set (MiB)", r => r.EndWorkingSetBytes / 1048576d), ("End private (MiB)", r => r.EndPrivateBytes / 1048576d),
            ("1 h working set (MiB)", r => r.HourWorkingSetBytes / 1048576d), ("1 h private (MiB)", r => r.HourPrivateBytes / 1048576d),
            ("GC heap (MB)", r => r.HeapMeanMB), ("Allocation (B/s)", r => r.AllocationMeanBytesPerSecond),
            ("CPU (% of machine)", r => r.CpuPercentOfMachine),
            ("Gen 0 collections", r => r.Gen0), ("Gen 1 collections", r => r.Gen1), ("Gen 2 collections", r => r.Gen2),
        };
        foreach (var metric in metrics)
        {
            double[] Values(SetupRow row) => row.Repeats.Select(metric.Read).OfType<double>().ToArray();
            var baseline = rows.FirstOrDefault(r => r.Setup.Id == "A" && r.Status == "measured");
            double[] reference = baseline is null ? [] : Values(baseline);
            foreach (var row in rows.Where(r => r.Status == "measured"))
            {
                var values = Values(row);
                string range = values.Length == 0 ? "N/A" :
                    FormattableString.Invariant($"{Median(values):0.##} [{values.Min():0.##}, {values.Max():0.##}]");
                string delta = values.Length == 0 || reference.Length == 0 ? "N/A" :
                    (Median(values) - Median(reference)).ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
                md.AppendLine($"| {row.Setup.Id} | {metric.Label} | {values.Length} | {range} | {delta} |");
            }
        }
        md.AppendLine();
        foreach (var limitation in Limitations) md.AppendLine($"- {limitation}");
        File.WriteAllText(path + ".tmp", md.ToString());
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
