using Microsoft.Diagnostics.Tracing;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Lattice.Tests")]

namespace Lattice.PerfHarness;

public sealed record StartupMeasurements(double ShellFirstFrameMs, double? TasksGridFirstPopulatedMs);

internal static class StartupTrace
{
    public static StartupMeasurements Read(string path, int processId, DateTime processStartUtc, int hosts)
    {
        var events = new List<StartupTraceEvent>();
        using var source = new EventPipeEventSource(path);
        source.Dynamic.All += data =>
        {
            if (data.ProviderName != "Lattice-Startup" || data.ProcessID != processId) return;
            double milliseconds = (data.TimeStamp.ToUniversalTime() - processStartUtc).TotalMilliseconds;
            events.Add(new((int)data.ID, milliseconds));
        };
        source.Process();
        return Read(events, hosts);
    }

    internal static StartupMeasurements Read(IEnumerable<StartupTraceEvent> events, int hosts)
    {
        StartupTraceEvent[] captured = events.ToArray();
        double[] shell = captured.Where(e => e.EventId == 1).Select(e => e.Milliseconds).ToArray();
        double[] tasks = captured.Where(e => e.EventId == 2).Select(e => e.Milliseconds).ToArray();
        double[] settled = captured.Where(e => e.EventId == 3).Select(e => e.Milliseconds).ToArray();
        int expectedTasks = hosts == 0 ? 0 : 1;
        if (shell.Length != 1 || tasks.Length != expectedTasks || settled.Length != expectedTasks)
            throw new InvalidDataException($"Missing/duplicate startup events: shell={shell.Length}, tasks={tasks.Length}, settled={settled.Length}; expected hosts={hosts}.");
        if (shell[0] < 0 || tasks.Any(t => t < 0))
            throw new InvalidDataException("Startup event predates OS process start.");
        if (hosts > 0 && (settled[0] < Math.Max(shell[0], tasks[0])
            || Array.FindIndex(captured, e => e.EventId == 3) < Array.FindLastIndex(captured, e => e.EventId is 1 or 2)))
            throw new InvalidDataException("StartupSettled must follow both individual milestones.");
        return new(shell[0], tasks.Length == 0 ? null : tasks[0]);
    }
}

internal sealed record StartupTraceEvent(int EventId, double Milliseconds);
