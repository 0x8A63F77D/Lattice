using System.Reflection;
using Lattice.Core;

namespace Lattice.App.Tests.Fakes;

/// <summary>
/// HostStore forwards HostMonitorManager.MessagesAdded as MessagesReceived. Real
/// polling couples that event with a SnapshotUpdated (which DOES raise Changed)
/// on every tick, so the forwarding contract — Find guard, disposed guard, and
/// the Changed decoupling — and any message-only VM behaviour can only be
/// exercised in isolation by raising the manager's event on its own. The event
/// is public but only its declaring type may invoke it, so the test reaches the
/// compiler's field-like backing delegate by reflection. This keeps the
/// message-only cases fully synchronous and deterministic. The same seam raises
/// StatusChanged / SnapshotUpdated for the #247 pending-work invariants.
/// </summary>
internal static class ManagerTestAccess
{
    public static void RaiseMessagesAdded(HostMonitorManager manager, MessagesAddedEventArgs args) =>
        Raise(manager, nameof(HostMonitorManager.MessagesAdded), args);

    public static void RaiseSnapshotUpdated(HostMonitorManager manager, HostSnapshot snapshot) =>
        Raise(manager, nameof(HostMonitorManager.SnapshotUpdated), snapshot);

    public static void RaiseStatusChanged(HostMonitorManager manager, ConnectionStatus status) =>
        Raise(manager, nameof(HostMonitorManager.StatusChanged), status);

    private static void Raise<T>(HostMonitorManager manager, string eventName, T args)
    {
        FieldInfo field = typeof(HostMonitorManager)
            .GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic)!;
        var handler = (EventHandler<T>?)field.GetValue(manager);
        handler?.Invoke(manager, args);
    }
}
