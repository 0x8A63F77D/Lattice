using System.Net;
using System.Net.Sockets;
using Lattice.App.Aggregation;
using Lattice.App.Charting;
using Lattice.Boinc.GuiRpc;
using Lattice.FakeDaemon;
using Microsoft.FSharp.Collections;
using Xunit;

namespace Lattice.App.Tests;

public class FakeDaemonStatisticsTests
{
    [Fact]
    public async Task Busy_fleet_projects_produce_real_chart_series_with_ninety_observed_days()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        await using var fleet = new DaemonFleet(port, 1, Workload.Create("busy"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var client = new BoincGuiRpcClient();
        await client.ConnectAsync("127.0.0.1", port, timeout.Token);
        var histories = StatisticsProjection.FromProjects(await client.GetProjectStatusAsync(timeout.Token),
            await client.GetStatisticsAsync(timeout.Token));
        Assert.Equal(20, histories.Count);
        var all = ListModule.OfSeq(histories);
        var visible = StatisticsChart.partition(all).Chips;
        var colors = SeriesColors.allocate(visible.Select(p => new SeriesKey(p.MasterUrl, p.Ordinal)), SeriesColors.empty);
        var series = StatisticsChart.seriesFor(CreditMetric.HostTotal, colors, all);
        Assert.Equal(6, series.Length);
        Assert.All(series, s =>
        {
            Assert.Equal(90, s.Points.Length);
            Assert.All(s.Points, p => Assert.True(p.Value is not null && p.Value.Value > 0));
            Assert.Equal(90, s.Points.Select(p => p.Day).Distinct().Count());
        });
    }
}
