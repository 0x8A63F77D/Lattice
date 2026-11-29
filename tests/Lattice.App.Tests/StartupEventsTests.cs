using System.Diagnostics.Tracing;
using Lattice.App.Infrastructure;
using Xunit;

namespace Lattice.App.Tests;

public class StartupEventsTests
{
    [Fact]
    public void Startup_events_are_named_and_each_emitted_once_and_disabled_calls_are_safe()
    {
        StartupEvents source = StartupEvents.Log;
        using (var listener = new StartupListener(source))
        {
            source.ShellFirstFrame();
            source.ShellFirstFrame();
            source.TasksGridFirstPopulated();
            source.TasksGridFirstPopulated();
            Assert.Null(source.ConstructionException);
            Assert.Equal("Lattice-Startup", source.Name);
            Assert.Equal(["ShellFirstFrame", "TasksGridFirstPopulated"], listener.Events);
        }
        Assert.False(source.IsEnabled());
        source.ShellFirstFrame();
        source.TasksGridFirstPopulated();
    }

    private sealed class StartupListener : EventListener
    {
        public List<string?> Events { get; } = [];
        public StartupListener(EventSource source) => EnableEvents(source, EventLevel.Informational);
        protected override void OnEventWritten(EventWrittenEventArgs eventData) => Events.Add(eventData.EventName);
    }
}
