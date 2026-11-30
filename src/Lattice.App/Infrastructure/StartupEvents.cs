using System.Diagnostics.Tracing;

namespace Lattice.App.Infrastructure;

// #225 baseline measurement: two milestones and their completion, collected by dotnet-trace.
[EventSource(Name = "Lattice-Startup")]
internal sealed class StartupEvents : EventSource
{
    internal static readonly StartupEvents Log = new();
    private int _shellFirstFrame;
    private int _tasksGridFirstPopulated;
    private int _completedMilestones;
    private int _startupSettled;

    // Tests use distinct provider names so the process-wide source can stay alive.
    internal StartupEvents(string name = "Lattice-Startup")
        : base(name, EventSourceSettings.EtwManifestEventFormat) { }

    [Event(1, Level = EventLevel.Informational)]
    public void ShellFirstFrame()
    {
        if (IsEnabled() && Interlocked.Exchange(ref _shellFirstFrame, 1) == 0)
        {
            WriteEvent(1);
            CompleteMilestone(1);
        }
    }

    [Event(2, Level = EventLevel.Informational)]
    public void TasksGridFirstPopulated()
    {
        if (IsEnabled() && Interlocked.Exchange(ref _tasksGridFirstPopulated, 1) == 0)
        {
            WriteEvent(2);
            CompleteMilestone(2);
        }
    }

    [NonEvent]
    private void CompleteMilestone(int milestone)
    {
        // Publish completion only after the individual event is written. The initial
        // one-shot claims can race; observing both claims does not imply both writes.
        if ((Interlocked.Or(ref _completedMilestones, milestone) | milestone) == 3)
            StartupSettled();
    }

    [Event(3, Level = EventLevel.Informational)]
    private void StartupSettled()
    {
        if (Interlocked.Exchange(ref _startupSettled, 1) == 0)
            WriteEvent(3);
    }
}
