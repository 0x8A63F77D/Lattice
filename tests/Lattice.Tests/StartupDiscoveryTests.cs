using System.Diagnostics;
using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class StartupDiscoveryTests
{
    [Theory]
    [InlineData("Lattice.exe", "lattice.EXE", "Lattice")]
    [InlineData("Alias.exe", "Lattice.exe", null)]
    [InlineData("Lattice.exe", null, null)]
    public void Windows_may_narrow_discovery_only_for_an_unambiguous_process_name(string executable, string? resolved, string? name) =>
        Assert.Equal(name, MeasurementRun.WindowsDiscoveryName(executable, resolved));

    [Fact]
    public void An_unexpectedly_exited_collector_with_a_live_child_requires_a_fresh_snapshot()
    {
        using var target = Process.GetCurrentProcess();
        var observations = new List<string>();
        bool observedExit = false;
        Process? FindTarget()
        {
            observations.Add("snapshot");
            return observedExit ? target : null;
        }
        int? ReadExitCode()
        {
            observations.Add("exit");
            observedExit = true;
            return 23;
        }
        Assert.Same(target, MeasurementRun.FindTraceTarget(FindTarget, ReadExitCode));
        Assert.Equal(["snapshot", "exit", "snapshot"], observations);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(23)]
    public async Task Collector_exit_without_a_verified_live_target_records_its_actual_status(int code)
    {
        var info = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe") : new ProcessStartInfo("/bin/sh");
        info.UseShellExecute = false;
        info.ArgumentList.Add(OperatingSystem.IsWindows() ? "/c" : "-c");
        info.ArgumentList.Add($"exit {code}");
        using var collector = Process.Start(info)!;
        await collector.WaitForExitAsync();
        int snapshots = 0;
        var error = Assert.Throws<IOException>(() => MeasurementRun.FindTraceTarget(
            () => { snapshots++; return null; }, () => collector.HasExited ? collector.ExitCode : null));
        Assert.Equal(2, snapshots);
        Assert.Contains($"exit code {code}", error.Message);
        Assert.Contains("startup.nettrace", error.Message);
    }

    [Fact]
    public void A_running_collector_and_empty_snapshot_continue_polling()
    {
        int snapshots = 0;
        Assert.Null(MeasurementRun.FindTraceTarget(() => { snapshots++; return null; }, () => null));
        Assert.Equal(1, snapshots);
    }
}
