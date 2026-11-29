using System.Diagnostics;
using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public sealed class LaunchedProcessesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Lattice.Cleanup.Tests", Guid.NewGuid().ToString("N"));
    private readonly List<Process> _owned = [];
    private string Shell => OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/sh";

    private string CopyShell(string directory)
    {
        string folder = Path.Combine(_root, directory);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, OperatingSystem.IsWindows() ? "CleanupProbe.exe" : "CleanupProbe");
        File.Copy(Shell, path);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private Process Start(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string arg in arguments) info.ArgumentList.Add(arg);
        Process process = Process.Start(info)!;
        _owned.Add(process);
        return process;
    }

    private Task Ready(Process process) => AssertReady(process);

    private static async Task AssertReady(Process process)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.Equal("READY", await process.StandardOutput.ReadLineAsync(timeout.Token));
    }

    private Process LongLived(string executable) => OperatingSystem.IsWindows()
        ? Start(executable, "/d", "/c", "echo READY&set /p LATTICE_WAIT=")
        : Start(executable, "-c", "printf 'READY\\n'; read value");

    [Fact]
    public async Task Exited_trace_parent_with_unobserved_live_child_is_cleaned_before_restore()
    {
        string executable = CopyShell("target");
        string script = Path.Combine(_root, OperatingSystem.IsWindows() ? "trace.cmd" : "trace.sh");
        File.WriteAllText(script, OperatingSystem.IsWindows()
            ? $"@echo off\r\nstart \"\" /b \"{executable}\" /d /c \"echo READY&set /p LATTICE_WAIT=\"\r\n"
            : $"\"{executable}\" -c \"printf 'READY\\n'; read value\" <&0 &\n");
        DateTime started = DateTime.UtcNow;
        Process trace = OperatingSystem.IsWindows() ? Start(Shell, "/d", "/c", script) : Start(Shell, script);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await trace.WaitForExitAsync(timeout.Token);
        await Ready(trace); // child's inherited output; parent has exited already
        Process child = Assert.Single(Process.GetProcessesByName("CleanupProbe").Where(p =>
            string.Equals(p.MainModule?.FileName, executable, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)));
        _owned.Add(child);
        Assert.False(child.HasExited);
        bool restored = false;
        await LaunchedProcesses.RestoreAfterStopAsync(executable, started, () =>
        {
            Assert.True(child.HasExited);
            restored = true;
        });
        Assert.True(restored);
    }

    [Fact]
    public async Task Cleanup_preserves_older_instances_and_same_named_executables_at_other_paths()
    {
        string executable = CopyShell("target");
        Process older = LongLived(executable);
        await Ready(older);
        DateTime started = DateTime.UtcNow;
        Process otherPath = LongLived(CopyShell("other"));
        Process target = LongLived(executable);
        await Ready(otherPath);
        await Ready(target);
        await LaunchedProcesses.StopAsync(executable, started);
        Assert.True(target.HasExited);
        Assert.False(older.HasExited);
        Assert.False(otherPath.HasExited);
    }

    public void Dispose()
    {
        foreach (Process process in _owned)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit();
            process.Dispose();
        }
        string resolved = Path.GetFullPath(_root);
        string allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Lattice.Cleanup.Tests")) + Path.DirectorySeparatorChar;
        if (!resolved.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid test cleanup path.");
        if (Directory.Exists(resolved)) Directory.Delete(resolved, recursive: true);
    }
}
