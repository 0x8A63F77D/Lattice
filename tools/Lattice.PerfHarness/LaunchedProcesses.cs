using System.Diagnostics;

namespace Lattice.PerfHarness;

public static class LaunchedProcesses
{
    public static async Task StopAsync(string executable, DateTime startedAfterUtc)
    {
        string target = Path.GetFullPath(executable);
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(target)))
        {
            using (process)
            {
                try
                {
                    if (process.HasExited || process.StartTime.ToUniversalTime() < startedAfterUtc) continue;
                    if (!string.Equals(process.MainModule?.FileName, target,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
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

    public static async Task RestoreAfterStopAsync(string executable, DateTime startedAfterUtc, Action restore)
    {
        await StopAsync(executable, startedAfterUtc);
        restore();
    }
}
