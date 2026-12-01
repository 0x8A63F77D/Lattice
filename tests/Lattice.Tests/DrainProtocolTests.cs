using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class DrainProtocolTests
{
    [Fact]
    public void Every_distinct_monitor_must_park_after_request_and_stay_parked_until_release()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var barrier = new DrainBarrier([a, b]);
        Assert.True(barrier.ParkAsync(a).IsCompletedSuccessfully);
        Assert.Equal(2, barrier.RemainingHosts);
        barrier.Request();
        var waitingA = barrier.ParkAsync(a);
        Assert.False(waitingA.IsCompleted);
        Assert.False(barrier.ParkAsync(a).IsCompleted);
        Assert.False(barrier.AllParked.IsCompleted);
        Assert.Equal(1, barrier.RemainingHosts);
        var waitingB = barrier.ParkAsync(b);
        Assert.True(barrier.AllParked.IsCompletedSuccessfully);
        Assert.Equal(0, barrier.RemainingHosts);
        Assert.False(waitingB.IsCompleted);
        barrier.Release();
        Assert.True(waitingA.IsCompletedSuccessfully);
        Assert.True(waitingB.IsCompletedSuccessfully);
    }

    [Fact]
    public void Harness_watchdog_allows_both_independent_waits_and_the_quiet_window()
    {
        Assert.True(DrainResult.UiFenceTimeoutSeconds > DrainResult.ProducerTimeoutSeconds);
        Assert.True(DrainResult.HarnessTimeoutSeconds >
            DrainResult.ProducerTimeoutSeconds + DrainResult.UiFenceTimeoutSeconds + DrainResult.QuietSeconds);
    }

    [Fact]
    public void Same_dispatcher_must_be_empty_at_fence_and_remain_quiet()
    {
        var proof = new DrainProof(7, 1, 1, 1, 1, 200, 200);
        var stop = new DrainCheckpoint(DateTimeOffset.UnixEpoch, TimeSpan.Zero, 100, 1, 5, 3);
        var drained = stop with { Completed = 5 };
        var first = new DrainGridMilestone(200, 1);
        var quiet = drained with { Elapsed = TimeSpan.FromSeconds(60) };
        var good = new DrainResult(proof, first, first, stop, stop, drained, quiet);
        good.Verify(7, 1, 200);
        Assert.Throws<InvalidDataException>(() => (good with { UiDrained = stop, QuietEnd = quiet with { Completed = 3 } }).Verify(7, 1, 200));
        Assert.Throws<InvalidDataException>(() => (good with { FullFleet = first with { Rows = 199 } }).Verify(7, 1, 200));
        Assert.Throws<InvalidDataException>(() => (good with { FirstNonempty = first with { MillisecondsFromProcessStart = double.NaN } }).Verify(7, 1, 200));
        Assert.Throws<InvalidDataException>(() => (good with { QuietEnd = quiet with { Elapsed = TimeSpan.FromSeconds(59) } }).Verify(7, 1, 200));
        Assert.Throws<InvalidDataException>(() => (good with { Parked = stop with { Elapsed = TimeSpan.FromSeconds(1) } }).Verify(7, 1, 200));
        var extra = quiet with { Posts = 6, Completed = 6 };
        Assert.Throws<InvalidDataException>(() => (good with { QuietEnd = extra }).Verify(7, 1, 200));
    }

    [Fact]
    public void Drain_refuses_false_green_from_incomplete_or_stale_ui()
    {
        var proof = new DrainProof(42, 30, 30, 30, 30, 135000, 135000);
        proof.Verify(42, 30, 4500);
        foreach (var bad in new[] { proof with { ProcessId = 43 }, proof with { Parked = 29 },
            proof with { Entries = 29 }, proof with { Connected = 29 }, proof with { LatestSnapshotsApplied = 29 },
            proof with { SnapshotRows = 0 }, proof with { UiRows = 0 } })
            Assert.Throws<InvalidDataException>(() => bad.Verify(42, 30, 4500));
    }
}
