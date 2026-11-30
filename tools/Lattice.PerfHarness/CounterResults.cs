using System.Text.Json;

namespace Lattice.PerfHarness;

public sealed record CounterSummary(int Samples, double First, double Last, double Mean, double Min, double Max, double Sum);

public static class CounterResults
{
    // These are the EventCounters display names emitted by the pinned dotnet-counters
    // 10.0.750501 (verified with a live net10.0 process); the unit is part of each name.
    public static readonly string[] Required =
    [
        "CPU Usage (%)", "Working Set (MB)", "GC Heap Size (MB)",
        "Gen 0 GC Count (Count / 1 sec)", "Gen 1 GC Count (Count / 1 sec)",
        "Gen 2 GC Count (Count / 1 sec)", "Allocation Rate (B / 1 sec)",
    ];

    public static Dictionary<string, CounterSummary> Read(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement[] events = document.RootElement.GetProperty("Events").EnumerateArray()
            .Where(e => e.GetProperty("provider").GetString() == "System.Runtime").ToArray();
        var summaries = new Dictionary<string, CounterSummary>();
        foreach (string name in Required)
        {
            double[] values = events.Where(e => e.GetProperty("name").GetString() == name)
                .Select(e => e.GetProperty("value").GetDouble()).ToArray();
            if (values.Length == 0 || values.Any(v => !double.IsFinite(v)))
                throw new InvalidDataException($"Missing or invalid counter: {name}. See counters.json and counters.stderr.log.");
            summaries[name] = new(values.Length, values[0], values[^1], values.Average(), values.Min(), values.Max(), values.Sum());
        }
        return summaries;
    }
}
