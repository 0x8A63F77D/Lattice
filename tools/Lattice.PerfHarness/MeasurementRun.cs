using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lattice.Core;
using Lattice.FakeDaemon;
using Microsoft.Win32;

namespace Lattice.PerfHarness;

internal sealed record RunOptions(string Executable, int Hosts, string Load, string Mode,
    string OutputDirectory, int StartPort = 39300, double MessagesPerSecond = 2);

internal static class MeasurementRun
{
    private const string Password = "lattice-perf";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task<SteadyStateRunResult> RunAsync(RunOptions options, CancellationToken ct)
    {
        string repo = FindRepository();
        MeasurementProtocol protocol = MeasurementProtocol.ForMode(options.Mode);
        string output = options.OutputDirectory;
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Use an empty output directory so measurements cannot overwrite evidence.");
        Directory.CreateDirectory(output);
        string configDirectory = Path.GetDirectoryName(LatticeConfig.DefaultPath)!;
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(configDirectory))))[..16];
        string tempRoot = Path.Combine(Path.GetTempPath(), "Lattice.PerfHarness-" + identity);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(tempRoot);
        else Directory.CreateDirectory(tempRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        // A held OS file handle releases automatically on kill, unlike a PID/boolean lock.
        using var runLock = new FileStream(Path.Combine(tempRoot, "run.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        RefuseExistingLattice(options.Executable);
        string backup = Path.Combine(tempRoot, "originals");
        Console.WriteLine($"Recovery journal: {backup}");
        ConfigIsolation.Recover(configDirectory, backup);
        RefuseLoginRegistration();
        var isolation = ConfigIsolation.Begin(configDirectory, backup);
        Process? app = null;
        ToolProcess? trace = null;
        ToolProcess? counters = null;
        ToolProcess? daemon = null;
        string stage = "preflight";
        DateTimeOffset date = DateTimeOffset.UtcNow;
        try
        {
            stage = "tool versions";
            var versions = new Dictionary<string, string>
            {
                ["dotnet-counters"] = await CaptureAsync("dotnet", ["dotnet-counters", "--version"], repo, ct),
                ["dotnet-trace"] = await CaptureAsync("dotnet", ["dotnet-trace", "--version"], repo, ct),
                ["harness"] = typeof(MeasurementRun).Assembly.GetName().Version?.ToString() ?? "unknown",
                ["traceEvent"] = typeof(Microsoft.Diagnostics.Tracing.EventPipeEventSource).Assembly.GetName().Version?.ToString() ?? "unknown",
            };
            stage = "fake daemon";
            Workload workload = Workload.Create(options.Load);
            string daemonAssembly = Path.Combine(AppContext.BaseDirectory, "Lattice.FakeDaemon.dll");
            daemon = new ToolProcess("dotnet", [daemonAssembly, options.StartPort.ToString(CultureInfo.InvariantCulture),
                options.Hosts.ToString(CultureInfo.InvariantCulture), options.Load, Password,
                options.MessagesPerSecond.ToString(CultureInfo.InvariantCulture)], repo, Path.Combine(output, "startup-daemon"));
            await WaitForDaemonAsync(daemon, Path.Combine(output, "startup-daemon.stdout.log"), ct);
            stage = "write isolated configuration";
            var hosts = Enumerable.Range(0, options.Hosts).Select(i => new HostConfig(
                Guid.NewGuid(), $"Perf host {i + 1:D2}", "127.0.0.1", options.StartPort + i, Password)).ToArray();
            new LatticeConfig(5, hosts).Save(LatticeConfig.DefaultPath);
            File.Delete(Path.Combine(configDirectory, "ui-state.json"));
            // Close the race between the initial refusal and product launch as far as
            // possible without changing the app's existing single-instance mechanism.
            RefuseExistingLattice(options.Executable);
            StartupRunResult? startupRun = null;
            if (options.Mode is not ("scaling-point" or "drain"))
            {
                stage = "launch under startup trace";
                string tracePath = Path.Combine(output, "startup.nettrace");
                // Stop on the milestone, flushing the nettrace BEFORE terminating the target.
                // The 60 s duration is a failure bound, not the normal collection duration.
                trace = new ToolProcess("dotnet", MeasurementProtocol.StartupArguments(options.Executable, tracePath, options.Hosts),
                    repo, Path.Combine(output, "startup-trace"));
                app = await FindLaunchedAppAsync(options.Executable, trace.Process, ct);
                DateTime startupStart = app.StartTime.ToUniversalTime();
                int startupPid = app.Id;
                stage = "startup trace completion";
                using (var flush = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    flush.CancelAfter(TimeSpan.FromSeconds(75));
                    await trace.WaitAsync(flush.Token);
                }
                if (trace.Process.ExitCode != 0)
                    throw new IOException($"Startup trace failed with exit code {trace.Process.ExitCode}. See startup-trace logs.");
                StartupMeasurements startup = StartupTrace.Read(tracePath, startupPid, startupStart, options.Hosts);
                await StopAppAsync(app);
                app = null;
                startupRun = new StartupRunResult(new(startupPid, startupStart, DateTimeOffset.UtcNow, MeasurementProtocol.Startup), startup);
                await trace.DisposeAsync();
                trace = null;
                await daemon.DisposeAsync();
                daemon = null;
            }

            if (daemon is not null) { await daemon.DisposeAsync(); daemon = null; }

            // A fresh daemon resets its message clock, and a fresh app never enables the
            // startup provider. Only dotnet-counters attaches during the polling window.
            stage = "steady-state daemon";
            daemon = new ToolProcess("dotnet", [daemonAssembly, options.StartPort.ToString(CultureInfo.InvariantCulture),
                options.Hosts.ToString(CultureInfo.InvariantCulture), options.Load, Password,
                options.MessagesPerSecond.ToString(CultureInfo.InvariantCulture)], repo, Path.Combine(output, "steady-state-daemon"));
            await WaitForDaemonAsync(daemon, Path.Combine(output, "steady-state-daemon.stdout.log"), ct);
            new LatticeConfig(5, hosts).Save(LatticeConfig.DefaultPath);
            File.Delete(Path.Combine(configDirectory, "ui-state.json"));
            RefuseExistingLattice(options.Executable);
            stage = "direct steady-state launch";
            await using var direct = new ToolProcess(options.Executable, [], repo, Path.Combine(output, "steady-state-app"),
                options.Mode == "drain" ? output : null);
            app = Process.GetProcessById(direct.Process.Id);
            DateTime processStart = app.StartTime.ToUniversalTime();
            int processId = app.Id;
            Console.WriteLine($"Startup PID {startupRun?.Run.ProcessId.ToString(CultureInfo.InvariantCulture) ?? "none"}; fresh steady-state PID {processId}; polling warmup {protocol.WarmupSeconds} s.");
            stage = "polling warmup memory";
            await DelayUntilAsync(processStart.AddSeconds(protocol.WarmupSeconds), app, daemon.Process, ct);
            MemorySample afterWarmup = Sample(app, processStart);
            stage = "polling counters";
            int seconds = protocol.PollingSeconds;
            string counterPath = Path.Combine(output, "counters.json");
            counters = new ToolProcess("dotnet", ["dotnet-counters", "collect", "--process-id", processId.ToString(CultureInfo.InvariantCulture),
                "--counters", "EventCounters\\System.Runtime[gc-heap-size,working-set,alloc-rate,gen-0-gc-count,gen-1-gc-count,gen-2-gc-count,cpu-usage]",
                "--refresh-interval", "1", "--format", "json", "--duration", TimeSpan.FromSeconds(seconds).ToString("dd\\:hh\\:mm\\:ss", CultureInfo.InvariantCulture),
                "--output", counterPath], repo, Path.Combine(output, "counters"));
            DateTime pollingStart = DateTime.UtcNow;
            TimeSpan cpuBefore = app.TotalProcessorTime;
            var samples = new List<MemorySample> { afterWarmup };
            while (!counters.Process.HasExited)
            {
                EnsureAlive(app, daemon.Process);
                samples.Add(Sample(app, processStart));
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
                if ((DateTime.UtcNow - pollingStart).TotalSeconds > seconds + 30)
                    throw new TimeoutException("dotnet-counters did not finish its bounded collection.");
            }
            await counters.WaitAsync(ct);
            if (counters.Process.ExitCode != 0) throw new IOException("dotnet-counters failed; see counters.stderr.log.");
            double cpuSeconds = (app.TotalProcessorTime - cpuBefore).TotalSeconds;
            double pollingWallSeconds = (DateTime.UtcNow - pollingStart).TotalSeconds;
            MemorySample pollingEnd = Sample(app, processStart);
            Dictionary<string, CounterSummary> counterSummaries = CounterResults.Read(await File.ReadAllTextAsync(counterPath, ct));
            MemorySample? afterOneHour = null;
            if (protocol.MemoryAtSeconds is int memoryAt)
            {
                stage = "one-hour memory";
                Console.WriteLine("Polling window complete; keeping the same process alive until one hour from process start.");
                await DelayUntilAsync(processStart.AddSeconds(memoryAt), app, daemon.Process, ct);
                afterOneHour = Sample(app, processStart);
            }
            if (options.Mode == "drain")
            {
                stage = "stop producers and drain UI";
                await ObserveDrainAsync(options, app, daemon.Process, processStart, ct);
            }
            await StopAppAsync(app);
            app = null;
            var steadyStateRun = new SteadyStateRunResult(new(processId, processStart, DateTimeOffset.UtcNow,
                options.Mode switch
                {
                    "drain" => MeasurementProtocol.Drain,
                    "scaling-point" => MeasurementProtocol.ScalingSteadyState,
                    _ => MeasurementProtocol.SteadyState,
                }),
                protocol.WarmupSeconds, seconds, pollingWallSeconds, afterWarmup, pollingEnd, afterOneHour, cpuSeconds,
                cpuSeconds / pollingWallSeconds / Environment.ProcessorCount * 100, counterSummaries);
            RunMeasurements? runs = startupRun is null ? null : RunMeasurements.Create(startupRun, steadyStateRun);
            stage = "write result";
            await File.WriteAllTextAsync(Path.Combine(output, "process-samples.json"), JsonSerializer.Serialize(samples, JsonOptions), ct);
            string hash;
            using (FileStream stream = File.OpenRead(options.Executable))
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
            var result = new
            {
                schemaVersion = options.Mode == "drain" ? 4 : startupRun is null ? 3 : 2, purpose = "Instrumented infrastructure validation, not an origin/main baseline.",
                dateUtc = date, os = RuntimeInformation.OSDescription,
                architecture = RuntimeInformation.OSArchitecture.ToString(), runtime = RuntimeInformation.FrameworkDescription,
                logicalProcessors = Environment.ProcessorCount, options.Hosts, options.Load, options.Mode,
                options.MessagesPerSecond, pollingIntervalSeconds = 5,
                versions, executable = options.Executable, executableSha256 = hash,
                artifactBytes = new FileInfo(options.Executable).Length,
                publishDirectoryBytes = Directory.EnumerateFiles(Path.GetDirectoryName(options.Executable)!, "*", SearchOption.AllDirectories)
                    .Sum(p => new FileInfo(p).Length),
                getStateBytes = Encoding.UTF8.GetByteCount(workload.State),
                startup = runs?.Startup, steadyState = steadyStateRun,
                rawFiles = options.Mode == "drain"
                    ? new[] { "counters.json", "process-samples.json", "drain-result.json", "drain-progress.json", "drain-process-samples.json" }
                    : startupRun is null ? new[] { "counters.json", "process-samples.json" }
                    : new[] { "startup.nettrace", "counters.json", "process-samples.json" },
            };
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(result, JsonOptions), ct);
            Console.WriteLine($"Wrote {Path.Combine(output, "result.json")}");
            return steadyStateRun;
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(Path.Combine(output, "failure.json"), JsonSerializer.Serialize(new
            {
                dateUtc = date, stage, error = ex.ToString(), options.Hosts, options.Load, options.Mode,
            }, JsonOptions), CancellationToken.None);
            throw;
        }
        finally
        {
            var failures = new List<Exception>();
            try { if (app is not null) await StopAppAsync(app); }
            catch (Exception ex) { failures.Add(ex); }
            // Stop collectors first so they cannot launch after discovery. Kill orphaned
            // targets BEFORE draining stdout: a child can inherit an already-exited
            // collector's pipe and otherwise keep ToolProcess.DisposeAsync waiting forever.
            foreach (ToolProcess? tool in new[] { counters, trace, daemon })
                try { tool?.Stop(); }
                catch (Exception ex) { failures.Add(ex); }
            try { await LaunchedProcesses.StopAsync(options.Executable, date.UtcDateTime); }
            catch (Exception ex) { failures.Add(ex); }
            // Attempt every drain even if another cleanup failed.
            foreach (ToolProcess? tool in new[] { counters, trace, daemon })
                try { if (tool is not null) await tool.DisposeAsync(); }
                catch (Exception ex) { failures.Add(ex); }
            // Unconditional even when app was never discovered or trace already exited.
            // A failed cleanup preserves the journal; restoration cannot race a writer.
            await LaunchedProcesses.RestoreAfterStopAsync(options.Executable, date.UtcDateTime, () =>
            {
                if (failures.Count > 0) throw new AggregateException("Cleanup failed; originals remain journaled. Exit remaining targets before recovery.", failures);
                isolation.Dispose();
            });
        }
    }

    private static async Task ObserveDrainAsync(RunOptions options, Process app, Process daemon, DateTime start, CancellationToken ct)
    {
        string output = options.OutputDirectory;
        string resultPath = Path.Combine(output, "drain-result.json");
        string errorPath = Path.Combine(output, "drain-error.txt");
        var samples = new List<MemorySample> { Sample(app, start) };
        var elapsed = Stopwatch.StartNew();
        File.WriteAllText(Path.Combine(output, "drain.request"), app.Id.ToString(CultureInfo.InvariantCulture));
        try
        {
            while (!File.Exists(resultPath))
            {
                EnsureAlive(app, daemon);
                if (File.Exists(errorPath)) throw new InvalidDataException(await File.ReadAllTextAsync(errorPath, ct));
                if (elapsed.Elapsed.TotalSeconds > DrainResult.HarnessTimeoutSeconds)
                    throw new TimeoutException("No drain result from measured binary. See drain-progress.json for the last recorded phase.");
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
                samples.Add(Sample(app, start));
            }
            EnsureAlive(app, daemon);
            DrainResult result = JsonSerializer.Deserialize<DrainResult>(await File.ReadAllTextAsync(resultPath, ct))
                ?? throw new InvalidDataException("Empty UI drain result.");
            result.Verify(app.Id, options.Hosts, Workload.TaskCount(options.Load));
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(output, "drain-process-samples.json"),
                JsonSerializer.Serialize(samples, JsonOptions), CancellationToken.None);
        }
    }

    private static async Task StopAppAsync(Process app)
    {
        if (!app.HasExited) app.Kill(entireProcessTree: true);
        await app.WaitForExitAsync(CancellationToken.None);
        app.Dispose();
    }

    private static MemorySample Sample(Process app, DateTime start)
    {
        app.Refresh();
        return new((DateTime.UtcNow - start).TotalSeconds, app.WorkingSet64, app.PrivateMemorySize64);
    }

    private static void EnsureAlive(Process app, Process daemon)
    {
        if (app.HasExited) throw new IOException("Lattice exited before collection completed; see trace logs.");
        if (daemon.HasExited) throw new IOException("FakeDaemon exited before collection completed; see daemon logs.");
    }

    private static async Task DelayUntilAsync(DateTime until, Process app, Process daemon, CancellationToken ct)
    {
        while (DateTime.UtcNow < until)
        {
            EnsureAlive(app, daemon);
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp((until - DateTime.UtcNow).TotalSeconds, 0, 1)), ct);
        }
        EnsureAlive(app, daemon);
    }

    private static async Task WaitForDaemonAsync(ToolProcess daemon, string log, CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (daemon.Process.HasExited) throw new IOException("FakeDaemon failed to bind; see daemon logs.");
            using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            if ((await reader.ReadToEndAsync(ct)).Contains("READY", StringComparison.Ordinal)) return;
            await Task.Delay(50, ct);
        }
        throw new TimeoutException("FakeDaemon did not report readiness.");
    }

    internal static string? WindowsDiscoveryName(string executable, string? resolved)
    {
        string name = Path.GetFileNameWithoutExtension(executable);
        // If a leaf alias and its target have different names, keep the path-based full scan.
        return string.Equals(name, Path.GetFileNameWithoutExtension(resolved), StringComparison.OrdinalIgnoreCase) ? name : null;
    }

    internal static Process? FindTraceTarget(Func<Process?> findLiveTarget, Func<int?> collectorExitCode)
    {
        Process? target = findLiveTarget();
        if (target is not null || collectorExitCode() is not int code) return target;
        // A surviving child can appear between the snapshot and observation of a collector failure.
        return findLiveTarget() ?? throw new IOException($"Startup collector exit code {code}. Could not verify the live apphost's path and OS creation time. See startup.nettrace (if present) and startup-trace logs.");
    }

    private static async Task<Process> FindLaunchedAppAsync(string executable, Process trace, CancellationToken ct)
    {
        var elapsed = Stopwatch.StartNew();
        DateTime started = trace.StartTime.ToUniversalTime();
        // Scanning every process's modules can outlast the first frame on Windows. A
        // name match only narrows this snapshot. IsCandidate still checks path and age.
        string? name = OperatingSystem.IsWindows()
            ? WindowsDiscoveryName(executable, ProcessIdentityPolicy.NormalizePath(executable)) : null;
        Process? FindLiveTarget()
        {
            Process[] candidates = name is null ? Process.GetProcesses() : Process.GetProcessesByName(name);
            Process? match = null;
            try
            {
                match = candidates.FirstOrDefault(p => LaunchedProcesses.IsCandidate(
                    () => p.HasExited ? (null, default) : (p.MainModule?.FileName, p.StartTime.ToUniversalTime()),
                    executable, started, message => Console.Error.WriteLine($"PID {p.Id}: {message}")));
                return match;
            }
            finally
            {
                foreach (var candidate in candidates)
                    if (candidate != match) candidate.Dispose();
            }
        }

        while (elapsed.Elapsed < TimeSpan.FromSeconds(60))
        {
            ct.ThrowIfCancellationRequested();
            Process? app = FindTraceTarget(FindLiveTarget, () => trace.HasExited ? trace.ExitCode : null);
            if (app is not null) return app;
            await Task.Delay(20, ct);
        }
        throw new TimeoutException("Startup discovery could not verify the apphost path and OS creation time within 60 seconds.");
    }

    private static void RefuseExistingLattice(string executable)
    {
        string target = Path.GetFileNameWithoutExtension(executable);
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                if (string.Equals(process.ProcessName, "Lattice", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(process.ProcessName, target, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Lattice is already running (PID {process.Id}). Exit it, including its tray resident process, before measuring.");
            }
        }
        // Also catch framework-hosted `dotnet Lattice.dll`, whose process name is
        // dotnet. Probe the product's existing exclusive instance lock read-only.
        string lockPath = Path.Combine(Path.GetDirectoryName(LatticeConfig.DefaultPath)!, "instance.lock");
        if (File.Exists(lockPath))
        {
            try { using FileStream probe = new(lockPath, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException ex)
            {
                throw new InvalidOperationException("Lattice's instance lock is held. Exit all Lattice instances before measuring.", ex);
            }
        }
    }

    private static void RefuseLoginRegistration()
    {
        // App.StartupPreference.SyncOnLaunch heals existing login entries to its running
        // binary. Refuse such a launch so measurement cannot repoint a real installation.
        bool registered;
        if (OperatingSystem.IsWindows())
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            registered = key?.GetValue("Lattice") is not null;
        }
        else if (OperatingSystem.IsMacOS())
            registered = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "LaunchAgents", "io.github.0x8a63f77d.lattice.plist"));
        else
            registered = File.Exists(Path.Combine(LoginRegistrationPaths.ConfigHome(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "autostart", "lattice.desktop"));
        if (registered) throw new InvalidOperationException("An existing Lattice start-at-login entry would be healed to the measurement binary. Use a separate OS test account or disable start-at-login before measuring.");
    }

    private static string FindRepository()
    {
        foreach (string start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            for (DirectoryInfo? dir = new(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, ".config", "dotnet-tools.json"))) return dir.FullName;
        throw new IOException("Cannot find .config/dotnet-tools.json. Run the harness from the repository.");
    }

    private static async Task<string> CaptureAsync(string executable, string[] arguments, string directory, CancellationToken ct)
    {
        var info = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using Process process = Process.Start(info) ?? throw new IOException($"Could not start {executable}.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new IOException($"Tool version query failed: {await stderr}. Run dotnet tool restore.");
            return (await stdout).Trim();
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
