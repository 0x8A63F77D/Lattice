using System.Text;
using System.Xml.Linq;
using Lattice.FakeDaemon;
using Xunit;

namespace Lattice.Tests;

public class WorkloadScalingTests
{
    [Theory]
    [InlineData("200", 200)]
    [InlineData("500", 500)]
    [InlineData("1000", 1000)]
    [InlineData("2250", 2250)]
    [InlineData("4500", 4500)]
    [InlineData("9000", 9000)]
    public void Task_count_tiers_keep_byte_density_within_three_percent(string tier, int count)
    {
        var workload = Workload.Create(tier);
        XElement state = XElement.Parse(workload.State);
        Assert.Equal(count, state.Descendants("result").Count());
        Assert.Equal(count, state.Descendants("workunit").Count());
        Assert.Equal(count / 10, state.Descendants("active_task").Count());
        Assert.Equal(count / 5, state.Descendants("ready_to_report").Count());
        double baseline = Encoding.UTF8.GetByteCount(Workload.Create("busy").State) / 4500.0;
        Assert.InRange(Encoding.UTF8.GetByteCount(workload.State) / count / baseline, 0.97, 1.03);
    }

    [Theory]
    [InlineData("small", "200")]
    [InlineData("busy", "4500")]
    public void Legacy_names_are_exact_aliases(string alias, string tier) =>
        Assert.True(Workload.Create(tier) == Workload.Create(alias));
}
