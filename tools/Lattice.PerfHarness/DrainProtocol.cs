namespace Lattice.PerfHarness;

// Also compiled into the instrumented app by drain-probe.patch.
public sealed class DrainBarrier(IEnumerable<Guid> hostIds)
{
    private readonly HashSet<Guid> _remaining = hostIds.ToHashSet();
    private readonly TaskCompletionSource _allParked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _requested;

    public int RemainingHosts { get { lock (_remaining) return _remaining.Count; } }
    public Task AllParked => _allParked.Task;
    public void Request() => _requested = true;
    public void Release() => _release.TrySetResult();

    public Task ParkAsync(Guid hostId)
    {
        if (!_requested) return Task.CompletedTask;
        lock (_remaining)
        {
            if (_remaining.Remove(hostId) && _remaining.Count == 0) _allParked.TrySetResult();
        }
        return _release.Task;
    }
}

public sealed record DrainProof(int ProcessId, int Parked, int Entries, int Connected,
    int LatestSnapshotsApplied, int SnapshotRows, int UiRows)
{
    public void Verify(int processId, int hosts, int tasks)
    {
        int expectedRows = checked(hosts * tasks);
        if (hosts <= 0 || tasks <= 0 || ProcessId != processId || Parked != hosts || Entries != hosts
            || Connected != hosts || LatestSnapshotsApplied != hosts || SnapshotRows != expectedRows || UiRows != expectedRows)
            throw new InvalidDataException($"Incomplete UI drain for PID {processId}, {hosts} hosts × {tasks} tasks: {this}");
    }
}

public sealed record DrainCheckpoint(DateTimeOffset Utc, TimeSpan Elapsed, long ManagedBytes, int Gen2Collections,
    long Posts, long Completed);
public sealed record DrainGridMilestone(int Rows, double MillisecondsFromProcessStart);
public sealed record DrainResult(DrainProof Proof, DrainGridMilestone FirstNonempty, DrainGridMilestone FullFleet,
    DrainCheckpoint Requested, DrainCheckpoint Parked,
    DrainCheckpoint UiDrained, DrainCheckpoint QuietEnd)
{
    public void Verify(int processId, int hosts, int tasks)
    {
        Proof.Verify(processId, hosts, tasks);
        if (FirstNonempty.Rows <= 0 || FirstNonempty.Rows > FullFleet.Rows || FullFleet.Rows != Proof.UiRows
            || !double.IsFinite(FirstNonempty.MillisecondsFromProcessStart) || !double.IsFinite(FullFleet.MillisecondsFromProcessStart)
            || FirstNonempty.MillisecondsFromProcessStart < 0
            || FullFleet.MillisecondsFromProcessStart < FirstNonempty.MillisecondsFromProcessStart)
            throw new InvalidDataException("Invalid Tasks reconciliation milestones.");
        if (Requested.Elapsed > Parked.Elapsed || Parked.Elapsed > UiDrained.Elapsed
            || QuietEnd.Elapsed - UiDrained.Elapsed < TimeSpan.FromSeconds(QuietSeconds))
            throw new InvalidDataException("Drain checkpoints out of order or quiet window incomplete.");
        if (UiDrained.Posts == 0 || UiDrained.Completed != UiDrained.Posts
            || QuietEnd.Posts != UiDrained.Posts || QuietEnd.Completed != UiDrained.Completed)
            throw new InvalidDataException("HostStore dispatcher did not drain or accepted new work during the quiet window.");
    }

    public const string DirectoryVariable = "LATTICE_PERF_DRAIN_DIRECTORY";
    public const int ProducerTimeoutSeconds = 120;
    public const int UiFenceTimeoutSeconds = 600;
    public const int QuietSeconds = 60;
    public const int HarnessTimeoutSeconds = ProducerTimeoutSeconds + UiFenceTimeoutSeconds + QuietSeconds + 10;
}
