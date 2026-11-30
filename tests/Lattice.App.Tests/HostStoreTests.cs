using Lattice.App.Infrastructure;
using Lattice.App.Tests.Fakes;
using Lattice.Core;
using Lattice.Tests;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Lattice.App.Tests;

public class HostStoreTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"lattice-test-{Guid.NewGuid():N}.json");
    private HostRegistry _registry = null!;
    private HostMonitorManager _manager = null!;

    public ValueTask InitializeAsync()
    {
        _registry = new HostRegistry(new LatticeConfig(5, []), _path);
        // Frozen fake clock: the settles here land on the immediate first poll or on
        // explicit wakes, so no natural steady-state poll is needed — freezing keeps
        // the poll cadence out of the settles entirely (see the class-level note on
        // TasksViewModelTests for the shared rationale).
        _manager = new HostMonitorManager(_registry, () => new FakeGuiRpcClient(), new FakeTimeProvider());
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _manager.DisposeAsync();
        File.Delete(_path);
    }

    [Fact]
    public void Seeds_one_entry_per_registered_host_with_disconnected_status()
    {
        var host = TestData.MakeHostConfig();
        _registry.AddHost(host);
        var store = new HostStore(_registry, _manager, new ImmediateUiDispatcher());

        var entry = Assert.Single(store.Hosts);
        Assert.Equal(host.Id, entry.Config.Id);
        Assert.Equal(HostConnectionState.Disconnected, entry.Status.State);
        Assert.Null(entry.Snapshot);
    }

    [Fact]
    public async Task Status_and_snapshot_flow_from_a_running_monitor()
    {
        _registry.AddHost(TestData.MakeHostConfig());
        var store = new HostStore(_registry, _manager, new ImmediateUiDispatcher());
        var changes = 0;
        store.Changed += (_, _) => Interlocked.Increment(ref changes);

        _manager.Start();

        await Wait.UntilAsync(
            () => store.Hosts[0].Status.State == HostConnectionState.Connected,
            "store should reach Connected");
        await Wait.UntilAsync(() => store.Hosts[0].Snapshot is not null, "snapshot should arrive");
        Assert.True(Volatile.Read(ref changes) > 0);
    }

    [Fact]
    public void Registry_add_and_remove_reshape_the_entry_list()
    {
        var store = new HostStore(_registry, _manager, new ImmediateUiDispatcher());
        Assert.Empty(store.Hosts);

        var host = TestData.MakeHostConfig();
        _registry.AddHost(host);
        Assert.Single(store.Hosts);

        _registry.RemoveHost(host.Id);
        Assert.Empty(store.Hosts);
    }

    [Fact]
    public void Interval_change_with_no_hosts_does_not_raise_Changed()
    {
        var store = new HostStore(_registry, _manager, new ImmediateUiDispatcher());
        var changes = 0;
        store.Changed += (_, _) => changes++;

        _registry.SetPollingInterval(30);

        // Nothing is cached, so nothing on screen depends on the interval —
        // a Changed here would only trigger a redundant re-render.
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Interval_change_with_hosts_raises_Changed_for_the_polling_status_text()
    {
        _registry.AddHost(TestData.MakeHostConfig());
        var store = new HostStore(_registry, _manager, new ImmediateUiDispatcher());
        var changes = 0;
        store.Changed += (_, _) => changes++;

        _registry.SetPollingInterval(30);

        Assert.Equal(1, changes);
    }

    [Fact]
    public void Registry_update_swaps_the_config_in_place()
    {
        var host = TestData.MakeHostConfig(name: "old");
        _registry.AddHost(host);
        var store = new HostStore(_registry, _manager, new ImmediateUiDispatcher());

        _registry.UpdateHost(host with { Name = "new" });

        Assert.Equal("new", Assert.Single(store.Hosts).Config.Name);
    }

    [Fact]
    public async Task Events_are_marshaled_through_the_dispatcher()
    {
        _registry.AddHost(TestData.MakeHostConfig());
        var queue = new QueueUiDispatcher();
        var store = new HostStore(_registry, _manager, queue);

        _manager.Start();
        await Wait.UntilAsync(() => queue.Pending > 0, "posts should arrive");

        // The marshaling contract itself: state must stay untouched until the
        // UI queue runs — pending events gate every mutation.
        Assert.Equal(HostConnectionState.Disconnected, store.Hosts[0].Status.State);
        Assert.Null(store.Hosts[0].Snapshot);

        await Wait.UntilAsync(() =>
        {
            queue.Drain();
            return store.Hosts[0].Status.State == HostConnectionState.Connected;
        }, "drained store should reach Connected");
    }

    [Fact]
    public async Task Disposed_store_ignores_queued_events()
    {
        _registry.AddHost(TestData.MakeHostConfig());
        var queue = new QueueUiDispatcher();
        var store = new HostStore(_registry, _manager, queue);
        var changed = false;
        store.Changed += (_, _) => changed = true;

        _manager.Start();
        await Wait.UntilAsync(() => queue.Pending > 0, "posts should arrive");

        store.Dispose();
        queue.Drain();

        Assert.Equal(HostConnectionState.Disconnected, store.Hosts[0].Status.State);
        Assert.False(changed);
    }

    [Fact]
    public async Task RequestRefresh_wakes_the_scoped_monitor()
    {
        // Own registry/manager so a single observable fake carries the Calls log.
        // The frozen fake clock is what guarantees no NATURAL periodic tick lands in
        // the wait window (which would let the test pass with an empty RequestRefresh);
        // the interval value is now irrelevant, so it stays at the fixture's 5s.
        var path = Path.Combine(Path.GetTempPath(), $"lattice-test-{Guid.NewGuid():N}.json");
        var registry = new HostRegistry(new LatticeConfig(5, []), path);
        var fake = new FakeGuiRpcClient();
        var manager = new HostMonitorManager(registry, () => fake, new FakeTimeProvider());
        try
        {
            var host = TestData.MakeHostConfig();
            registry.AddHost(host);
            var store = new HostStore(registry, manager, new ImmediateUiDispatcher());
            manager.Start();
            // Snapshot ⇒ the first tick's get_results is done; the loop is now in
            // its (frozen) poll wait, so only RequestRefresh can trigger another one.
            await Wait.UntilAsync(() => store.Hosts[0].Snapshot is not null, "first poll should complete");
            var before = fake.Calls.Count(c => c == "get_results");

            store.RequestRefresh(host.Id);

            await Wait.UntilAsync(
                () => fake.Calls.Count(c => c == "get_results") > before,
                "an immediate poll should follow the refresh request");
        }
        finally
        {
            await manager.DisposeAsync();
            File.Delete(path);
        }
    }

    [Fact]
    public void MessagesReceived_fires_after_drain_with_the_host_id_and_batch()
    {
        var host = TestData.MakeHostConfig();
        _registry.AddHost(host);
        var queue = new QueueUiDispatcher();
        var store = new HostStore(_registry, _manager, queue);
        MessagesAddedEventArgs? received = null;
        store.MessagesReceived += (_, e) => received = e;

        var batch = new[] { TestData.MakeMessage(1), TestData.MakeMessage(2) };
        ManagerTestAccess.RaiseMessagesAdded(_manager, new MessagesAddedEventArgs(host.Id, batch));

        // Marshaling contract: nothing is delivered until the UI queue runs.
        Assert.Null(received);
        queue.Drain();

        Assert.NotNull(received);
        Assert.Equal(host.Id, received!.HostId);
        Assert.Same(batch, received.Messages);   // forwarded verbatim
    }

    [Fact]
    public void Message_batch_does_not_raise_Changed()
    {
        var host = TestData.MakeHostConfig();
        _registry.AddHost(host);
        var queue = new QueueUiDispatcher();
        var store = new HostStore(_registry, _manager, queue);
        var changes = 0;
        store.Changed += (_, _) => changes++;
        var received = 0;
        store.MessagesReceived += (_, _) => received++;

        ManagerTestAccess.RaiseMessagesAdded(_manager, new MessagesAddedEventArgs(host.Id, [TestData.MakeMessage(1)]));
        queue.Drain();

        // Batches arrive every poll tick; forwarding one must NOT rebuild the
        // snapshot-driven views — it rides its own channel, not Changed.
        Assert.Equal(0, changes);
        Assert.Equal(1, received);
    }

    [Fact]
    public void Disposed_store_drops_queued_message_batch()
    {
        var host = TestData.MakeHostConfig();
        _registry.AddHost(host);
        var queue = new QueueUiDispatcher();
        var store = new HostStore(_registry, _manager, queue);
        var received = 0;
        store.MessagesReceived += (_, _) => received++;

        ManagerTestAccess.RaiseMessagesAdded(_manager, new MessagesAddedEventArgs(host.Id, [TestData.MakeMessage(1)]));
        store.Dispose();
        queue.Drain();

        Assert.Equal(0, received);
    }

    [Fact]
    public void Message_batch_for_a_host_not_in_the_store_is_dropped()
    {
        _registry.AddHost(TestData.MakeHostConfig());
        var queue = new QueueUiDispatcher();
        var store = new HostStore(_registry, _manager, queue);
        var received = 0;
        store.MessagesReceived += (_, _) => received++;

        // HostId absent from the store (as after a removal that raced the queued
        // batch). The Find guard drops it, same as the status/snapshot paths.
        ManagerTestAccess.RaiseMessagesAdded(_manager, new MessagesAddedEventArgs(Guid.NewGuid(), [TestData.MakeMessage(1)]));
        queue.Drain();

        Assert.Equal(0, received);
    }

    // ---- #247: bounded pending UI work (QueueUiDispatcher + Drain, no wall-clock) ----

    private static HostSnapshot Snap(Guid hostId, string tag) =>
        new(hostId, tag, DateTimeOffset.UnixEpoch, FakeGuiRpcClient.DefaultStatus, [], [], []);

    private static ConnectionStatus Status(Guid hostId, HostConnectionState state, int attempt = 0) =>
        new(hostId, state, attempt, null, null, null);

    private HostStore StoreWith(QueueUiDispatcher queue, params HostConfig[] hosts)
    {
        foreach (var h in hosts) _registry.AddHost(h);
        return new HostStore(_registry, _manager, queue);
    }

    [Fact]
    public void Pending_snapshots_are_bounded_to_one_per_host_and_newest_wins()
    {
        var host = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, host);

        for (var i = 0; i < 5; i++)
            ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, $"s{i}"));

        Assert.Equal(1, queue.Pending);
        // The retained-memory bound: a flush already being posted does NOT bound
        // the list, so count the queued snapshots themselves.
        Assert.Equal(1, store.PendingSnapshotCount);
        queue.Drain();
        Assert.Equal(0, store.PendingCount);
        Assert.Equal("s4", store.Hosts[0].Snapshot!.HostName);
    }

    [Fact]
    public void Pending_snapshots_are_bounded_per_host_across_a_fleet()
    {
        var hosts = Enumerable.Range(0, 5).Select(_ => TestData.MakeHostConfig()).ToArray();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, hosts);

        for (var round = 0; round < 10; round++)
            foreach (var h in hosts)
                ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(h.Id, $"r{round}"));

        Assert.Equal(1, queue.Pending);
        Assert.Equal(hosts.Length, store.PendingSnapshotCount);   // 5, not 50
    }

    [Fact]
    public void Dispose_releases_the_pending_queue()
    {
        var host = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, host);

        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s0"));
        store.Dispose();

        // Before the queued flush ever runs, the retained snapshots are released.
        Assert.Equal(0, store.PendingCount);
    }

    [Fact]
    public void Pending_snapshots_across_hosts_raise_Changed_once_per_drain()
    {
        var a = TestData.MakeHostConfig();
        var b = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, a, b);
        var changes = 0;
        store.Changed += (_, _) => changes++;

        foreach (var host in new[] { a, b })
            for (var i = 0; i < 3; i++)
                ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, $"s{i}"));
        queue.Drain();

        Assert.Equal(1, changes);
        Assert.Equal("s2", store.Hosts[0].Snapshot!.HostName);
        Assert.Equal("s2", store.Hosts[1].Snapshot!.HostName);
    }

    [Fact]
    public void Status_and_snapshot_burst_raises_Changed_once_and_keeps_final_state()
    {
        var host = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, host);
        var changes = 0;
        store.Changed += (_, _) => changes++;

        ManagerTestAccess.RaiseStatusChanged(_manager, Status(host.Id, HostConnectionState.Connected));
        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s0"));
        ManagerTestAccess.RaiseStatusChanged(_manager, Status(host.Id, HostConnectionState.Retrying, 1));
        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s1"));
        queue.Drain();

        Assert.Equal(1, changes);
        Assert.Equal(HostConnectionState.Retrying, store.Hosts[0].Status.State);
        Assert.Equal("s1", store.Hosts[0].Snapshot!.HostName);
    }

    [Fact]
    public void Status_changes_keep_their_order_around_a_replaced_snapshot()
    {
        var host = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, host);

        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s0"));
        ManagerTestAccess.RaiseStatusChanged(_manager, Status(host.Id, HostConnectionState.Retrying, 1));
        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s1"));
        ManagerTestAccess.RaiseStatusChanged(_manager, Status(host.Id, HostConnectionState.Connected));
        queue.Drain();

        // Last status wins; the replaced snapshot must not reorder the statuses.
        Assert.Equal(HostConnectionState.Connected, store.Hosts[0].Status.State);
        Assert.Equal("s1", store.Hosts[0].Snapshot!.HostName);
    }

    [Fact]
    public void Message_batches_are_never_dropped_or_reordered_between_snapshots()
    {
        var host = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, host);
        var seen = new List<int>();
        store.MessagesReceived += (_, e) => seen.Add(e.Messages[0].Seqno);

        ManagerTestAccess.RaiseMessagesAdded(_manager, new MessagesAddedEventArgs(host.Id, [TestData.MakeMessage(1)]));
        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s0"));
        ManagerTestAccess.RaiseMessagesAdded(_manager, new MessagesAddedEventArgs(host.Id, [TestData.MakeMessage(2)]));
        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s1"));
        ManagerTestAccess.RaiseMessagesAdded(_manager, new MessagesAddedEventArgs(host.Id, [TestData.MakeMessage(3)]));
        queue.Drain();

        Assert.Equal([1, 2, 3], seen);
    }

    [Fact]
    public void Host_removal_discards_that_hosts_pending_work()
    {
        var keep = TestData.MakeHostConfig();
        var gone = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, keep, gone);
        var changes = 0;
        store.Changed += (_, _) => changes++;
        var received = new List<Guid>();
        store.MessagesReceived += (_, e) => received.Add(e.HostId);

        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(gone.Id, "x"));
        ManagerTestAccess.RaiseMessagesAdded(_manager, new MessagesAddedEventArgs(gone.Id, [TestData.MakeMessage(1)]));
        _registry.RemoveHost(gone.Id);
        var afterRemoval = changes;   // the registry's own Changed
        queue.Drain();

        Assert.Equal(afterRemoval, changes);
        Assert.Empty(received);
        Assert.Single(store.Hosts);
    }

    [Fact]
    public void Dispose_discards_pending_snapshot_work()
    {
        var host = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, host);
        var changed = false;
        store.Changed += (_, _) => changed = true;

        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s0"));
        store.Dispose();
        queue.Drain();

        Assert.False(changed);
        Assert.Null(store.Hosts[0].Snapshot);
    }

    [Fact]
    public void Events_arriving_after_a_drain_schedule_a_fresh_flush()
    {
        var host = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, host);
        var changes = 0;
        store.Changed += (_, _) => changes++;

        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s0"));
        queue.Drain();
        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "s1"));
        Assert.Equal(1, queue.Pending);
        queue.Drain();

        Assert.Equal(2, changes);
        Assert.Equal("s1", store.Hosts[0].Snapshot!.HostName);
    }

    [Fact]
    public void Pending_work_for_a_removed_host_does_not_land_on_a_re_added_host_with_the_same_id()
    {
        var host = TestData.MakeHostConfig();
        var queue = new QueueUiDispatcher();
        var store = StoreWith(queue, host);

        ManagerTestAccess.RaiseSnapshotUpdated(_manager, Snap(host.Id, "stale"));
        ManagerTestAccess.RaiseStatusChanged(_manager, Status(host.Id, HostConnectionState.Connected));
        _registry.RemoveHost(host.Id);
        _registry.AddHost(host);
        queue.Drain();

        // Find() alone cannot tell the old incarnation from the new one.
        Assert.Null(store.Hosts[0].Snapshot);
        Assert.Equal(HostConnectionState.Disconnected, store.Hosts[0].Status.State);
    }
}
