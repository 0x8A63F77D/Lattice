using System.Diagnostics.Tracing;
using Lattice.App.Infrastructure;
using Xunit;

namespace Lattice.App.Tests;

public class StartupEventsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Startup_settles_once_after_both_milestones_in_either_order(bool tasksFirst)
    {
        using var source = new StartupEvents("Lattice-Startup-Tests-" + Guid.NewGuid());
        Assert.False(source.IsEnabled());
        source.ShellFirstFrame();
        source.TasksGridFirstPopulated();
        using (var listener = new StartupListener(source))
        {
            Action first = tasksFirst ? source.TasksGridFirstPopulated : source.ShellFirstFrame;
            Action second = tasksFirst ? source.ShellFirstFrame : source.TasksGridFirstPopulated;
            first();
            first();
            Assert.Equal([tasksFirst ? "TasksGridFirstPopulated" : "ShellFirstFrame"], listener.Events);
            second();
            second();
            first();
            Assert.Null(source.ConstructionException);
            Assert.Equal("Lattice-Startup", StartupEvents.Log.Name);
            Assert.Equal(tasksFirst
                ? ["TasksGridFirstPopulated", "ShellFirstFrame", "StartupSettled"]
                : new[] { "ShellFirstFrame", "TasksGridFirstPopulated", "StartupSettled" }, listener.Events);
        }
        Assert.False(source.IsEnabled());
        source.ShellFirstFrame();
        source.TasksGridFirstPopulated();
    }

    [Fact]
    public void Shell_alone_never_settles_zero_host_startup()
    {
        using var source = new StartupEvents("Lattice-Startup-Tests-" + Guid.NewGuid());
        using var listener = new StartupListener(source);
        source.ShellFirstFrame();
        source.ShellFirstFrame();
        Assert.Equal(["ShellFirstFrame"], listener.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Settled_waits_until_both_event_writes_return(bool tasksFirst)
    {
        using var source = new StartupEvents("Lattice-Startup-Tests-" + Guid.NewGuid());
        using var listener = new StartupListener(source);
        Action first = tasksFirst ? source.TasksGridFirstPopulated : source.ShellFirstFrame;
        Action second = tasksFirst ? source.ShellFirstFrame : source.TasksGridFirstPopulated;
        string firstName = tasksFirst ? "TasksGridFirstPopulated" : "ShellFirstFrame";
        string?[] duringFirstWrite = [];
        listener.OnEvent = name =>
        {
            if (name != firstName) return;
            // Deterministically complete the second milestone while the first
            // WriteEvent is still delivering to its listener; no timing dependency.
            second();
            duringFirstWrite = listener.Events.ToArray();
        };
        first();
        Assert.Equal(2, duringFirstWrite.Length);
        Assert.DoesNotContain("StartupSettled", duringFirstWrite);
        Assert.Equal(3, listener.Events.Count);
        Assert.Equal("StartupSettled", listener.Events[^1]);
    }

    private sealed class StartupListener : EventListener
    {
        public List<string?> Events { get; } = [];
        public Action<string?>? OnEvent { get; set; }
        public StartupListener(EventSource source) => EnableEvents(source, EventLevel.Informational);
        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            Events.Add(eventData.EventName);
            OnEvent?.Invoke(eventData.EventName);
        }
    }
}
