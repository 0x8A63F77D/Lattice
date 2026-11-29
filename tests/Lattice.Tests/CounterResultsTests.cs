using System.Text.Json;
using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class CounterResultsTests
{
    [Fact]
    public void Retains_units_and_summarizes_zero_values_without_inventing_missing_metrics()
    {
        // Synthetic steady-state dotnet-counters fixture: no startup trace counters.
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "perf", "counters.json"));
        var result = CounterResults.Read(json);
        Assert.Equal(7, result.Count);
        Assert.All(result.Values, summary => Assert.Equal(new CounterSummary(3, 0, 4, 2, 0, 4, 6), summary));
        Assert.Throws<InvalidDataException>(() => CounterResults.Read("{\"Events\":[]}"));
    }
}
