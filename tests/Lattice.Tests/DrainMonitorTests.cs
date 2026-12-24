using Lattice.Core;
using Lattice.PerfHarness;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Lattice.Tests;

public class DrainMonitorTests
{
    [Fact]
    public async Task Parking_at_poll_boundary_preserves_connection_and_last_completed_publication()
    {
        var config = TestData.MakeHostConfig();
        var barrier = new DrainBarrier([config.Id]);
        await using var monitor = new HostMonitor(config, () => new FakeGuiRpcClient(), new FakeTimeProvider(), 5);
        monitor.InterleaveProbe = point => point == InterleavePoints.PollBeforeWait
            ? barrier.ParkAsync(config.Id) : Task.CompletedTask;
        int published = 0;
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.SnapshotUpdated += (_, _) =>
        {
            if (Interlocked.Increment(ref published) == 2) second.SetResult();
        };
        barrier.Request();
        monitor.Start();
        try
        {
            await barrier.AllParked.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HostConnectionState.Connected, monitor.Status.State);
            Assert.NotNull(monitor.Snapshot);
            monitor.RequestRefresh();
            Assert.Equal(1, Volatile.Read(ref published));
        }
        finally { barrier.Release(); }

        await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
