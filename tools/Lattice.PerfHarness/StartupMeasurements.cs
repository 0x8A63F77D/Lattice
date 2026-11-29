using Microsoft.Diagnostics.Tracing;

namespace Lattice.PerfHarness;

public sealed record StartupMeasurements(double ShellFirstFrameMs, double? TasksGridFirstPopulatedMs);

internal static class StartupTrace
{
    public static StartupMeasurements Read(string path, int processId, DateTime processStartUtc, int hosts)
    {
        var shell = new List<double>();
        var tasks = new List<double>();
        using var source = new EventPipeEventSource(path);
        source.Dynamic.All += data =>
        {
            if (data.ProviderName != "Lattice-Startup" || data.ProcessID != processId) return;
            double milliseconds = (data.TimeStamp.ToUniversalTime() - processStartUtc).TotalMilliseconds;
            if ((int)data.ID == 1) shell.Add(milliseconds);
            if ((int)data.ID == 2) tasks.Add(milliseconds);
        };
        source.Process();
        if (shell.Count != 1 || tasks.Count != (hosts == 0 ? 0 : 1))
            throw new InvalidDataException($"Missing/duplicate startup events: shell={shell.Count}, tasks={tasks.Count}; expected hosts={hosts}.");
        if (shell[0] < 0 || tasks.Any(t => t < 0))
            throw new InvalidDataException("Startup event predates OS process start.");
        return new(shell[0], tasks.Count == 0 ? null : tasks[0]);
    }
}
