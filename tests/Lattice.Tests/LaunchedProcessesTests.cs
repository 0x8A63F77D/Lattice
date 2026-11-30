using System.Diagnostics;
using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public sealed class LaunchedProcessesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Lattice.Cleanup.Tests", Guid.NewGuid().ToString("N"));
    private readonly List<Process> _owned = [];
    // macOS /bin/sh re-execs the selected system shell, losing the copied path.
    private string Shell => OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "cmd.exe")
        : OperatingSystem.IsMacOS() ? "/bin/bash" : "/bin/sh";

    private string CopyShell(string directory)
    {
        string folder = Path.Combine(_root, directory);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, OperatingSystem.IsWindows() ? "CleanupProbe.exe" : "CleanupProbe");
        File.Copy(Shell, path);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return Assert.IsType<string>(ProcessIdentityPolicy.NormalizePath(path));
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
    public async Task Copied_probe_keeps_its_executable_identity()
    {
        string executable = CopyShell("identity");
        Process probe = LongLived(executable);
        await Ready(probe);
        Assert.False(probe.HasExited);
        Assert.Equal(executable, ProcessIdentityPolicy.NormalizePath(Assert.IsType<string>(probe.MainModule?.FileName)),
            ignoreCase: OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unresolved_path_is_not_killed_and_preserves_journal(bool targetPath)
    {
        string executable = CopyShell("unresolved");
        Process target = LongLived(executable);
        await Ready(target);
        string config = Path.Combine(_root, "config");
        string backup = Path.Combine(_root, "journal");
        Directory.CreateDirectory(config);
        string path = Path.Combine(config, "config.json");
        File.WriteAllText(path, "original");
        var isolation = ConfigIsolation.Begin(config, backup);
        File.WriteAllText(path, "measurement");
        string alias = Path.Combine(_root, "alias");
        string? Normalize(string value) => value == alias
            ? targetPath ? null : executable
            : value == executable
            ? ProcessIdentityPolicy.NormalizePath(value, part => part == executable ? (true, null) : (false, null))
            : ProcessIdentityPolicy.NormalizePath(value);
        int restores = 0;
        await Assert.ThrowsAsync<IOException>(() => LaunchedProcesses.RestoreAfterStopAsync(alias, DateTime.MinValue,
            () => { restores++; isolation.Dispose(); },
            () => LaunchedProcesses.StopAsync(alias, DateTime.MinValue, p => p.StartTime.ToUniversalTime(), Normalize)));
        Assert.False(target.HasExited);
        Assert.Equal(0, restores);
        Assert.True(File.Exists(Path.Combine(backup, "ready.json")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(backup, "config.json")));
        Assert.Equal("measurement", File.ReadAllText(path));
    }

    [Fact]
    public async Task Successful_kill_does_not_need_another_state_probe()
    {
        await LaunchedProcesses.StopCandidateAsync(123, () => Task.CompletedTask,
            () => throw new InvalidOperationException("unexpected state probe"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Failed_kill_and_failed_state_probe_preserve_journal(bool killDenied, bool probeDenied)
    {
        string config = Path.Combine(_root, "config");
        string backup = Path.Combine(_root, "journal");
        Directory.CreateDirectory(config);
        string path = Path.Combine(config, "config.json");
        File.WriteAllText(path, "original");
        var isolation = ConfigIsolation.Begin(config, backup);
        File.WriteAllText(path, "measurement");
        Exception killError = killDenied ? new System.ComponentModel.Win32Exception(5) : new InvalidOperationException("kill raced exit");
        Exception probeError = probeDenied ? new System.ComponentModel.Win32Exception(5) : new InvalidOperationException("no process handle");
        var calls = new List<string>();
        int restores = 0;
        Exception? error = await Record.ExceptionAsync(() => LaunchedProcesses.RestoreAfterStopAsync("unused", DateTime.MinValue,
            () => { restores++; isolation.Dispose(); },
            () => LaunchedProcesses.StopCandidateAsync(123,
                () => { calls.Add("kill"); return Task.FromException(killError); },
                () => { calls.Add("probe"); throw probeError; })));
        Assert.Equal(["kill", "probe"], calls);
        Assert.Equal(0, restores);
        Assert.True(File.Exists(Path.Combine(backup, "ready.json")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(backup, "config.json")));
        Assert.Equal("measurement", File.ReadAllText(path));
        IOException failure = Assert.IsType<IOException>(error);
        Assert.Contains("Cannot confirm target cleanup for PID 123", failure.Message);
        AggregateException causes = Assert.IsType<AggregateException>(failure.InnerException);
        Assert.Equal([killError, probeError], causes.InnerExceptions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_kill_restores_only_after_confirmed_exit(bool exited)
    {
        int restores = 0;
        Task Stop() => LaunchedProcesses.StopCandidateAsync(123,
            () => Task.FromException(new System.ComponentModel.Win32Exception(5)), () => exited);
        Exception? error = await Record.ExceptionAsync(() => LaunchedProcesses.RestoreAfterStopAsync("unused", DateTime.MinValue,
            () => restores++, Stop));
        Assert.Equal(exited ? 1 : 0, restores);
        if (exited) Assert.Null(error);
        else Assert.IsType<IOException>(error);
    }

    [Fact]
    public async Task Failed_stop_preserves_journal_and_next_start_recovers_without_overwriting_originals()
    {
        string config = Path.Combine(_root, "config");
        string backup = Path.Combine(_root, "journal");
        Directory.CreateDirectory(config);
        string path = Path.Combine(config, "config.json");
        File.WriteAllText(path, "original");
        var isolation = ConfigIsolation.Begin(config, backup);
        File.WriteAllText(path, "measurement");
        int restores = 0;
        await Assert.ThrowsAsync<IOException>(() => LaunchedProcesses.RestoreAfterStopAsync("unused", DateTime.UtcNow,
            () => { restores++; isolation.Dispose(); }, () => Task.FromException(new IOException("kill denied"))));
        Assert.Equal(0, restores);
        Assert.Equal("measurement", File.ReadAllText(path));
        Assert.True(File.Exists(Path.Combine(backup, "ready.json")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(backup, "config.json")));
        // A new invocation runs recovery before it takes another backup.
        using (ConfigIsolation.Begin(config, backup))
        {
            Assert.Equal("original", File.ReadAllText(path));
            Assert.Equal("original", File.ReadAllText(Path.Combine(backup, "config.json")));
            File.WriteAllText(path, "second measurement");
        }
        Assert.Equal("original", File.ReadAllText(path));
        Assert.False(Directory.Exists(backup));
        ConfigIsolation.Recover(config, backup);
        Assert.Equal("original", File.ReadAllText(path));
    }

    [Fact]
    public async Task Exited_trace_parent_with_unobserved_live_child_is_cleaned_before_restore()
    {
        string executable = CopyShell("target");
        string script = Path.Combine(_root, OperatingSystem.IsWindows() ? "trace.cmd" : "trace.sh");
        File.WriteAllText(script, OperatingSystem.IsWindows()
            ? $"@echo off\r\nstart \"\" /b \"{executable}\" /d /c \"echo READY&set /p LATTICE_WAIT=\"\r\n"
            // Save stdin before the asynchronous subshell can replace fd 0 with
            // /dev/null. The test keeps the pipe writer open after trace exits.
            : $"exec 3<&0\n\"{executable}\" -c 'printf \"READY %s\\n\" \"$$\"; read value' <&3 3<&- &\n");
        DateTime started = DateTime.UtcNow;
        Process trace = OperatingSystem.IsWindows() ? Start(Shell, "/d", "/c", script) : Start(Shell, script);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await trace.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, trace.ExitCode);
        Process child;
        if (OperatingSystem.IsWindows())
        {
            await Ready(trace); // child's inherited output; parent has exited already
            child = Assert.Single(Process.GetProcessesByName("CleanupProbe").Where(p =>
                string.Equals(p.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase)));
        }
        else
        {
            // The child announces its PID after exec. No process-name/path guess
            // or delay is needed to distinguish it from the exited launcher.
            string ready = Assert.IsType<string>(await trace.StandardOutput.ReadLineAsync(timeout.Token));
            Assert.StartsWith("READY ", ready);
            child = Process.GetProcessById(int.Parse(ready["READY ".Length..], System.Globalization.CultureInfo.InvariantCulture));
        }
        _owned.Add(child);
        Assert.False(child.HasExited);
        Assert.Equal(executable, ProcessIdentityPolicy.NormalizePath(Assert.IsType<string>(child.MainModule?.FileName)),
            ignoreCase: OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());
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
        // A pre-existing target is refused by production preflight. Model an older
        // tick explicitly here: on Linux both real launches can share one 10 ms
        // bucket, which cannot establish the temporal distinction this test needs.
        await LaunchedProcesses.StopAsync(executable, started,
            process => process.Id == older.Id ? started.AddSeconds(-1) : process.StartTime.ToUniversalTime());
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
