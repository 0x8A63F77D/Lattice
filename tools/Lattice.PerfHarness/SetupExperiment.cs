using System.Collections;
using System.Runtime.InteropServices;

namespace Lattice.PerfHarness;

internal static class SetupExperiment
{
    private const string Project = "src/Lattice.App/Lattice.App.csproj";

    public static async Task<int> RunAsync(SetupOptions options, CancellationToken ct)
    {
        if (options.Rid != RuntimeInformation.RuntimeIdentifier)
            throw new ArgumentException($"Use the harness host RID {RuntimeInformation.RuntimeIdentifier} for native builds and launches.");
        if (!File.Exists(Path.Combine(options.Repo, Project)) || !File.Exists(Path.Combine(options.Repo, ".config", "dotnet-tools.json")))
            throw new ArgumentException($"Missing Lattice.App or diagnostic tool manifest in {options.Repo}.");
        RequireSeparateOutput(options.Repo, options.Output);
        if (Directory.Exists(options.Output) && Directory.EnumerateFileSystemEntries(options.Output).Any())
            throw new IOException("Setup experiments require an empty output directory.");
        Directory.CreateDirectory(options.Output);
        using var claim = new FileStream(Path.Combine(options.Output, "experiment.lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        string oldDirectory = Environment.CurrentDirectory;
        const string avaloniaTelemetry = "AVALONIA_TELEMETRY_OPTOUT";
        const string sdkTelemetry = "DOTNET_CLI_TELEMETRY_OPTOUT";
        string? oldAvalonia = Environment.GetEnvironmentVariable(avaloniaTelemetry);
        string? oldSdk = Environment.GetEnvironmentVariable(sdkTelemetry);
        try
        {
            Environment.SetEnvironmentVariable(avaloniaTelemetry, "1");
            Environment.SetEnvironmentVariable(sdkTelemetry, "1");
            Environment.CurrentDirectory = options.Repo; // MeasurementRun resolves its pinned tool manifest from the working directory.
            return await RunMatrix(options, ct);
        }
        finally
        {
            Environment.CurrentDirectory = oldDirectory;
            Environment.SetEnvironmentVariable(avaloniaTelemetry, oldAvalonia);
            Environment.SetEnvironmentVariable(sdkTelemetry, oldSdk);
        }
    }

    internal static void RequireSeparateOutput(string repo, string output)
    {
        string Canonical(string p) => ProcessIdentityPolicy.NormalizePath(p)
            ?? throw new IOException($"Cannot resolve path: {p}");
        string relative = Path.GetRelativePath(Canonical(repo), Canonical(output));
        if (!Path.IsPathFullyQualified(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Choose an output directory outside the product checkout so build globs cannot consume previous rows.");
    }

    private static async Task<int> RunMatrix(SetupOptions options, CancellationToken ct)
    {
        string Prefix(string name) => Path.Combine(options.Output, name);
        string sdk = await SetupEvidence.Capture("dotnet", ["--version"], options.Repo, Prefix("sdk"), ct);
        await SetupEvidence.Capture("dotnet", ["--info"], options.Repo, Prefix("dotnet-info"), ct);
        if (sdk != SetupDefinition.Sdk || Environment.Version.ToString() != SetupDefinition.Runtime)
            throw new InvalidOperationException($"Expected SDK {SetupDefinition.Sdk}, runtime {SetupDefinition.Runtime}; found {sdk}, {Environment.Version}.");
        var overrides = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .Select(e => e.Key.ToString()!).Where(IsRuntimeOverride).Order().ToArray();
        if (overrides.Length != 0)
            throw new InvalidOperationException($"Unset runtime overrides for a controlled comparison: {string.Join(", ", overrides)}.");

        string commit = await SetupEvidence.Capture("git", ["rev-parse", "HEAD"], options.Repo, Prefix("product-head"), ct);
        string status = await SetupEvidence.Capture("git", ["status", "--porcelain", "--untracked-files=all", "--", "src"], options.Repo, Prefix("product-status"), ct);
        // Capture staged and unstaged product changes. CI's outer provenance records the patch/tooling ref as well.
        string patch = Prefix("product.patch");
        await SetupEvidence.Capture("git", ["diff", "--binary", "--no-ext-diff", $"--output={patch}", "HEAD", "--", "src"], options.Repo, Prefix("product-diff"), ct);
        // git diff omits new files (including instrumentation applied to an older target).
        string untracked = await SetupEvidence.Capture("git", ["ls-files", "--others", "--exclude-standard", "-z", "--", "src"],
            options.Repo, Prefix("untracked-product-files"), ct);
        var newFiles = new List<SetupFile>();
        foreach (string path in untracked.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            string dest = Path.Combine(options.Output, "untracked-product", path);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(Path.Combine(options.Repo, path), dest);
            newFiles.Add(SetupEvidence.DescribeFile(dest, path));
        }
        var provenance = new
        {
            productCommit = commit, productStatus = status, untrackedProduct = newFiles, productPatchSha256 = SetupEvidence.DescribeFile(patch, patch).Sha256,
            harness = SetupEvidence.DescribeFile(typeof(SetupExperiment).Assembly.Location, "Lattice.PerfHarness.dll"),
            sdk, runtime = Environment.Version.ToString(), os = RuntimeInformation.OSDescription, options.Rid,
            logicalProcessors = Environment.ProcessorCount, startedUtc = DateTimeOffset.UtcNow,
            avaloniaTelemetryOptOut = Environment.GetEnvironmentVariable("AVALONIA_TELEMETRY_OPTOUT"),
            dotnetCliTelemetryOptOut = Environment.GetEnvironmentVariable("DOTNET_CLI_TELEMETRY_OPTOUT"),
        };
        var rows = options.Setups.Select(s => new SetupRow(s, s.PlannedRepeats(options.Mode, options.Repeats))).ToList();
        void Report()
        {
            SetupEvidence.Write(Prefix("summary.json"), new { schemaVersion = 1, provenance, options.Hosts, options.Load,
                options.Mode, requestedRepeats = options.Repeats, limitations = SetupComparison.Limitations, rows });
            SetupComparison.WriteReport(Prefix("summary.md"), options, commit, rows);
        }
        Report();
        bool stopLaunches = false;
        foreach (var row in rows)
        {
            string directory = Path.Combine(options.Output, row.Setup.Id);
            Directory.CreateDirectory(directory);
            try
            {
                ct.ThrowIfCancellationRequested();
                await Publish(options, row, directory, ct);
                if (row.Status == "published" && options.Mode != "publish-only")
                {
                    if (stopLaunches)
                    {
                        row.Status = "measurement-skipped";
                        row.Reason = "An earlier measurement failed. No more applications launched in this experiment.";
                    }
                    else
                    {
                        row.Status = "measurement";
                        await Measure(options, row, directory, ct);
                        row.Status = "measured";
                    }
                }
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                row.Reason = $"Cancelled during {row.Status}.";
                row.Status = "cancelled";
                foreach (var pending in rows.Where(r => r.Status == "pending")) pending.Status = "not-started";
                throw;
            }
            catch (Exception ex)
            {
                if (row.Status == "measurement") stopLaunches = true;
                row.Reason = ex.Message;
                row.Status += "-failed";
                File.WriteAllText(Path.Combine(directory, "failure.log"), ex.ToString());
            }
            finally
            {
                SetupEvidence.Write(Path.Combine(directory, "build.json"), row);
                Report();
                Console.WriteLine($"{row.Setup.Id} {row.Status}: {row.Reason}");
            }
        }
        return rows.Any(r => r.Status is "measured" or "published")
            && rows.All(r => r.Status is "measured" or "published" or "stock-profile-unavailable") ? 0 : 1;
    }

    internal static bool IsRuntimeOverride(string name)
    {
        int separator = name.IndexOf('_');
        if (separator < 0 || !(name[..separator].Equals("DOTNET", StringComparison.OrdinalIgnoreCase)
            || name[..separator].Equals("COMPlus", StringComparison.OrdinalIgnoreCase))) return false;
        string suffix = name[(separator + 1)..];
        string[] switches = ["Tiered", "TC_", "ReadyToRun", "ZapDisable", "gc", "Jit", "EnableDiagnostics",
            "DiagnosticPorts", "DefaultDiagnosticPortSuspend", "PROCESSOR_COUNT"];
        return switches.Any(s => suffix.StartsWith(s, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task Publish(SetupOptions options, SetupRow row, string directory, CancellationToken ct)
    {
        string artifacts = Path.Combine(directory, "artifacts");
        string publish = Path.Combine(directory, "publish");
        var setup = row.Setup;
        var properties = setup.Properties();
        SetupEvidence.Write(Path.Combine(directory, "properties.json"), properties);
        string[] shared = [Project, "-r", options.Rid, "--artifacts-path", artifacts, "--disable-build-servers", "-m:1",
            "-warnaserror", .. properties.Select(p => $"-p:{p.Key}={p.Value}")];
        async Task<bool> Run(string stage, string[] extra)
        {
            row.Status = stage;
            string prefix = Path.Combine(directory, stage);
            int code = await SetupEvidence.Execute("dotnet", [stage, .. shared, $"-bl:{prefix}.binlog", .. extra],
                options.Repo, prefix, ct);
            row.ExitCode = code;
            if (code == 0) return true;
            string? diagnostic = new[] { prefix + ".stdout.log", prefix + ".stderr.log" }.SelectMany(File.ReadLines)
                .FirstOrDefault(l => l.Contains("error ", StringComparison.OrdinalIgnoreCase));
            row.Status = stage + "-failed";
            row.Reason = $"dotnet {stage} exited {code}. {diagnostic?.Trim() ?? $"See {stage} logs."}";
            return false;
        }

        if (!await Run("restore", [])) return;
        if (setup.NativeAot)
        {
            row.Status = "compiler-pack";
            string assets = Path.Combine(artifacts, "obj", "Lattice.App", "project.assets.json");
            row.CompilerPack = SetupEvidence.ReadCompilerPack(assets, options.Rid);
            if (setup.StockPgo && row.CompilerPack.StockProfiles.Length == 0)
            {
                row.Status = "stock-profile-unavailable";
                row.Reason = $"{row.CompilerPack.Package} has no mibc/*.mibc inputs. Publish and measurement skipped.";
                return;
            }
        }
        // Pin the executable that the targets invoke to the exact restored and fingerprinted
        // host pack. Otherwise an inherited IlcToolsPath can silently redirect native compilation.
        string[] compilerPath = row.CompilerPack is { } pack
            ? [$"-p:IlcToolsPath={Path.GetDirectoryName(pack.Compiler.Path)}"] : [];
        bool published = await Run("publish", ["--no-restore", "-o", publish, .. compilerPath]);
        string? rsp = setup.NativeAot ? SetupEvidence.SaveCompilerResponse(artifacts, directory) : null;
        if (!published) return;
        row.Status = "publish-evidence";
        if (setup.NativeAot)
        {
            if (rsp is null) throw new InvalidDataException("Successful Native AOT publish lacks Lattice.ilc.rsp.");
            row.CompilerProfiles = setup.VerifyCompilerInputs(File.ReadLines(rsp), row.CompilerPack!.StockProfiles.Select(f => f.Path).ToArray());
        }
        else SetupEvidence.VerifyJit(setup, publish, directory);

        row.Artifact = SetupEvidence.RecordArtifact(publish, directory, AppHost(publish));
        row.Status = "published";
    }

    private static string AppHost(string publish) => Path.Combine(publish, OperatingSystem.IsWindows() ? "Lattice.exe" : "Lattice");

    private static async Task Measure(SetupOptions options, SetupRow row, string directory, CancellationToken ct)
    {
        string executable = AppHost(Path.Combine(directory, "publish"));
        for (int i = 0; i < row.PlannedRepeats; i++)
        {
            string id = $"repeat-{i + 1:D2}";
            string dest = Path.Combine(directory, id);
            var steady = await MeasurementRun.RunAsync(new(executable, options.Hosts, options.Load, options.Mode, dest), ct);
            // RunAsync can fail after writing result.json during cleanup. Only consume the result after success.
            row.Repeats.Add(SetupComparison.ReadRepeat(id, Path.Combine(dest, "result.json"),
                $"{row.Setup.Id}/{id}/result.json", row.Artifact!, steady));
        }
    }
}
