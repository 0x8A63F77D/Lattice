using System.Diagnostics.Tracing;

namespace Lattice.App.Infrastructure;

// #225 baseline measurement: two process-wide startup milestones, collected by dotnet-trace.
[EventSource(Name = "Lattice-Startup")]
internal sealed class StartupEvents : EventSource
{
    internal static readonly StartupEvents Log = new();
    private int _shellFirstFrame;
    private int _tasksGridFirstPopulated;

    [Event(1, Level = EventLevel.Informational)]
    public void ShellFirstFrame()
    {
        if (IsEnabled() && Interlocked.Exchange(ref _shellFirstFrame, 1) == 0)
            WriteEvent(1);
    }

    [Event(2, Level = EventLevel.Informational)]
    public void TasksGridFirstPopulated()
    {
        if (IsEnabled() && Interlocked.Exchange(ref _tasksGridFirstPopulated, 1) == 0)
            WriteEvent(2);
    }
}
