using System.Diagnostics;

namespace Lattice.PerfHarness;

public static class LaunchedProcesses
{
    // Linux starttime is expressed in USER_HZ ticks (normally 100 Hz). The
    // preflight refuses existing targets; this allowance can therefore only admit
    // a just-launched target, provided no user starts another app during the run.
    public static TimeSpan StartPrecision => OperatingSystem.IsLinux() ? TimeSpan.FromMilliseconds(10) : TimeSpan.Zero;

    public static bool IsCandidate(Func<(string? Path, DateTime Start)> inspect, string executable,
        DateTime? startedAfterUtc, Action<string> log)
    {
        try
        {
            var identity = inspect();
            return ProcessIdentityPolicy.Matches(executable, identity.Path,
                OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), ProcessIdentityPolicy.NormalizePath)
                && (startedAfterUtc is null || ProcessIdentityPolicy.StartedDuringRun(identity.Start, startedAfterUtc.Value, StartPrecision));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Protected unrelated processes are not evidence of a live target.
            // A positively identified target's kill failure still fails closed below.
            log($"Skipped uninspectable process: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    public static Task StopAsync(string executable, DateTime startedAfterUtc) =>
        StopAsync(executable, startedAfterUtc, process => process.StartTime.ToUniversalTime());

    public static async Task StopAsync(string executable, DateTime startedAfterUtc, Func<Process, DateTime> startTimeUtc)
    {
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                if (!IsCandidate(() => process.HasExited ? (null, default) :
                    (process.MainModule?.FileName, startTimeUtc(process)),
                    executable, startedAfterUtc, message => Console.Error.WriteLine($"PID {process.Id}: {message}"))) continue;
                try
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // An exit racing discovery/kill is harmless. A live, uninspectable
                    // candidate is not: leave the journal intact instead of restoring.
                    if (!process.HasExited) throw new IOException($"Cannot confirm target cleanup for PID {process.Id}; original configuration remains journaled.", ex);
                }
            }
        }
    }

    public static async Task RestoreAfterStopAsync(string executable, DateTime startedAfterUtc, Action restore,
        Func<Task>? stop = null)
    {
        await (stop is null ? StopAsync(executable, startedAfterUtc) : stop());
        restore();
    }
}
