using System.Diagnostics;
using Lattice.Core;

namespace Lattice.App.Infrastructure;

/// <summary>One host's UI-facing state. Mutated on the UI thread only.</summary>
public sealed class HostEntry
{
    internal HostEntry(HostConfig config, ConnectionStatus status)
    {
        Config = config;
        Status = status;
    }

    public HostConfig Config { get; internal set; }
    public ConnectionStatus Status { get; internal set; }
    public HostSnapshot? Snapshot { get; internal set; }
}

/// <summary>
/// The single class that touches the event/UI thread boundary. Manager events
/// (background threads) are marshaled via IUiDispatcher.Post; registry events
/// already run on the UI thread (HostRegistry's single-threaded contract — all
/// mutations come from ViewModels). Everything downstream reads UI-thread state.
/// </summary>
public sealed class HostStore : IDisposable
{
    private readonly HostRegistry _registry;
    private readonly HostMonitorManager _manager;
    private readonly IUiDispatcher _dispatcher;
    private readonly List<HostEntry> _hosts = [];
    private bool _disposed;

    // #247: ordered pending UI work. Manager events arrive on background threads
    // and are queued here under _pendingGate; ONE flush closure is posted whenever
    // the queue goes empty -> non-empty, so dispatcher depth is O(1) however far
    // production outpaces the UI thread. Invariants: at most one pending snapshot
    // per host (a newer one replaces the older and moves to the tail, so status
    // order is preserved); message batches and statuses are never dropped or
    // reordered; Changed is raised once per flush.
    private readonly object _pendingGate = new();
    private readonly List<PendingItem> _pending = [];

    private abstract record PendingItem(Guid HostId);
    private sealed record PendingStatus(ConnectionStatus Status) : PendingItem(Status.HostId);
    private sealed record PendingSnapshot(HostSnapshot Snapshot) : PendingItem(Snapshot.HostId);
    private sealed record PendingMessages(MessagesAddedEventArgs Args) : PendingItem(Args.HostId);

    public HostStore(HostRegistry registry, HostMonitorManager manager, IUiDispatcher dispatcher)
    {
        _registry = registry;
        _manager = manager;
        _dispatcher = dispatcher;
        foreach (HostConfig host in registry.Hosts)
            _hosts.Add(new HostEntry(host, InitialStatus(host.Id)));
        registry.Changed += OnRegistryChanged;
        manager.StatusChanged += OnStatusChanged;
        manager.SnapshotUpdated += OnSnapshotUpdated;
        manager.MessagesAdded += OnMessagesAdded;
    }

    public IReadOnlyList<HostEntry> Hosts => _hosts;

    /// <summary>Test seam (InternalsVisibleTo): queued-but-unapplied items, the memory
    /// bound #247 is about. Flush order/coalescing are invisible through final state,
    /// so the bound itself must be observable.</summary>
    internal int PendingCount { get { lock (_pendingGate) return _pending.Count; } }

    /// <summary>Test seam: queued snapshots (each retains a whole HostSnapshot).</summary>
    internal int PendingSnapshotCount { get { lock (_pendingGate) return _pending.Count(p => p is PendingSnapshot); } }

    /// <summary>The monitor manager behind this store — exposed so ShellViewModel can
    /// construct <see cref="HostControlService"/> over the SAME manager instance
    /// (the control lane must nudge the monitors this store listens to).</summary>
    internal HostMonitorManager Manager => _manager;

    /// <summary>Passthrough for the "Polling every {0}s" status text (Tasks view et al).</summary>
    public int PollingIntervalSeconds => _registry.PollingIntervalSeconds;

    /// <summary>Ask the scoped monitor(s) to poll now. Null = all hosts.</summary>
    public void RequestRefresh(Guid? hostId = null)
    {
        foreach (HostMonitor monitor in _manager.Monitors)
            if (hostId is null || monitor.HostId == hostId)
                monitor.RequestRefresh();
    }

    /// <summary>Raised on the UI thread whenever any entry (or the list) changed.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised on the UI thread with each host's freshly polled message batch.
    /// Deliberately separate from <see cref="Changed"/>: messages arrive every
    /// poll tick and must not trigger a full rebuild of the snapshot-driven
    /// views. Consumers own retention/dedup (EventLogViewModel's MessageLog —
    /// reconnect replays are deduped there by message identity, so this event
    /// forwards batches verbatim, replay or not).
    /// </summary>
    public event EventHandler<MessagesAddedEventArgs>? MessagesReceived;

    public void Dispose()
    {
        // Runs on the UI thread, as do the queued Post closures below — the
        // flag is therefore a deterministic guard, not a racy one.
        _disposed = true;
        lock (_pendingGate) _pending.Clear();
        _registry.Changed -= OnRegistryChanged;
        _manager.StatusChanged -= OnStatusChanged;
        _manager.SnapshotUpdated -= OnSnapshotUpdated;
        _manager.MessagesAdded -= OnMessagesAdded;
        Changed = null;
        MessagesReceived = null;
    }

    private static ConnectionStatus InitialStatus(Guid hostId) =>
        new(hostId, HostConnectionState.Disconnected, 0, null, null, null);

    private HostEntry? Find(Guid hostId) => _hosts.FirstOrDefault(h => h.Config.Id == hostId);

    private void OnRegistryChanged(object? sender, RegistryChangedEventArgs e)
    {
        Debug.Assert(_dispatcher.CheckAccess(), "HostRegistry mutations must come from the UI thread.");
        switch (e.Kind)
        {
            case RegistryChangeKind.HostAdded:
                _hosts.Add(new HostEntry(e.Host!, InitialStatus(e.Host!.Id)));
                break;
            case RegistryChangeKind.HostRemoved:
                _hosts.RemoveAll(h => h.Config.Id == e.Host!.Id);
                lock (_pendingGate) _pending.RemoveAll(p => p.HostId == e.Host!.Id);
                break;
            case RegistryChangeKind.HostUpdated:
                if (Find(e.Host!.Id) is { } updated)
                    updated.Config = e.Host!;
                break;
            case RegistryChangeKind.IntervalChanged:
                // Settings reads the registry directly; nothing cached here. With no
                // entries there is no "Polling every {0}s" text on screen either, so
                // raising Changed would only trigger a redundant re-render.
                if (_hosts.Count == 0) return;
                break;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnStatusChanged(object? sender, ConnectionStatus status) =>
        Enqueue(new PendingStatus(status), replaceSnapshot: false);

    private void OnSnapshotUpdated(object? sender, HostSnapshot snapshot) =>
        Enqueue(new PendingSnapshot(snapshot), replaceSnapshot: true);

    private void OnMessagesAdded(object? sender, MessagesAddedEventArgs e) =>
        Enqueue(new PendingMessages(e), replaceSnapshot: false);

    private void Enqueue(PendingItem item, bool replaceSnapshot)
    {
        bool schedule;
        lock (_pendingGate)
        {
            // Decide BEFORE the replacement: removing the older snapshot can empty
            // the list, but a flush is already posted for it.
            schedule = _pending.Count == 0;
            if (replaceSnapshot)
                _pending.RemoveAll(p => p is PendingSnapshot && p.HostId == item.HostId);
            _pending.Add(item);
        }
        if (schedule) _dispatcher.Post(Flush);
    }

    /// <summary>UI thread: applies the whole pending queue in arrival order, then
    /// raises Changed once if any status/snapshot landed.</summary>
    private void Flush()
    {
        PendingItem[] batch;
        lock (_pendingGate)
        {
            batch = [.. _pending];
            _pending.Clear();
        }
        if (_disposed) return;

        var changed = false;
        foreach (PendingItem item in batch)
        {
            if (_disposed) return;   // a MessagesReceived handler may dispose the store
            // Same guard for every kind: an item can be queued behind the host's
            // removal (Codex P2, round 2 — forwarding would resurrect rows).
            if (Find(item.HostId) is not { } entry) continue;
            switch (item)
            {
                case PendingStatus s:
                    entry.Status = s.Status;
                    changed = true;
                    break;
                case PendingSnapshot s:
                    entry.Snapshot = s.Snapshot;
                    changed = true;
                    break;
                case PendingMessages m:
                    MessagesReceived?.Invoke(this, m.Args);
                    break;
            }
        }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }
}
