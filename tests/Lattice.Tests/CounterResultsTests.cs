using System.Text.Json;
using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class CounterResultsTests
{
    [Fact]
    public void Retains_units_and_summarizes_zero_values_without_inventing_missing_metrics()
    {
        string json = JsonSerializer.Serialize(new
        {
            Events = CounterResults.Required.SelectMany(name => new[] { 0.0, 2.0, 4.0 }
                .Select(value => new { name, value, provider = "System.Runtime" })),
        });
        var result = CounterResults.Read(json);
        Assert.Equal(7, result.Count);
        Assert.All(result.Values, summary => Assert.Equal(new CounterSummary(3, 0, 4, 2, 0, 4, 6), summary));
        Assert.Throws<InvalidDataException>(() => CounterResults.Read("{\"Events\":[]}"));
    }
}
