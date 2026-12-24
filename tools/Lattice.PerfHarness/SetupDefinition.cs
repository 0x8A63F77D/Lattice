using System.Globalization;
using Lattice.FakeDaemon;

namespace Lattice.PerfHarness;

public sealed record SetupDefinition(string Id, string Description, bool NativeAot, string Preference,
    bool StockPgo = false, bool ReadyToRun = false)
{
    public const string Sdk = "10.0.404";
    public const string Runtime = "10.0.15";
    private static readonly SetupDefinition[] Matrix =
    [
        new("A", "JIT, dynamic PGO", false, ""),
        new("B", "Native AOT, balanced", true, ""),
        new("C", "Native AOT, size", true, "Size"),
        new("D", "Native AOT, size + stock static PGO", true, "Size", StockPgo: true),
        new("E", "Native AOT, speed", true, "Speed"),
        new("F", "Native AOT, speed + stock static PGO", true, "Speed", StockPgo: true),
        new("G", "ReadyToRun + JIT, dynamic PGO", false, "", ReadyToRun: true),
    ];

    public static SetupDefinition[] Select(string list)
    {
        var ids = list.Split(',');
        if (ids.Distinct().Count() != ids.Length || ids.Any(id => !Matrix.Any(s => s.Id == id)))
            throw new ArgumentException("Use distinct setup letters A through G separated by commas.");
        return ids.Select(id => Matrix.Single(s => s.Id == id)).ToArray();
    }

    public int PlannedRepeats(string mode, int requested) =>
        mode == "publish-only" ? 0 : Id == "A" && mode == "screening" ? Math.Max(2, requested) : requested;

    public Dictionary<string, string> Properties()
    {
        static string Flag(bool value) => value ? "true" : "false";
        var properties = new Dictionary<string, string>
        {
            ["Configuration"] = "Release",
            ["RuntimeFrameworkVersion"] = Runtime,
            ["SelfContained"] = "true",
            ["PublishSingleFile"] = "false",
            ["EnableCompressionInSingleFile"] = "false",
            ["IncludeNativeLibrariesForSelfExtract"] = "false",
            ["PublishAot"] = Flag(NativeAot),
            ["PublishTrimmed"] = Flag(NativeAot),
            ["PublishReadyToRun"] = Flag(ReadyToRun),
            ["OptimizationPreference"] = Preference,
            ["IlcPgoOptimize"] = Flag(StockPgo),
            ["TieredCompilation"] = Flag(!NativeAot),
            ["TieredCompilationQuickJit"] = Flag(!NativeAot),
            ["TieredPGO"] = Flag(!NativeAot),
            ["ServerGarbageCollection"] = "false",
            ["ConcurrentGarbageCollection"] = "true",
            ["EventSourceSupport"] = "true",
        };
        if (NativeAot) properties["TrimmerSingleWarn"] = "false";
        return properties;
    }

    // The SDK's Speed default enables IlcPgoOptimize, but even a true property can
    // expand to zero MibcFile items. Only the actual ILC response file is evidence.
    public string[] VerifyCompilerInputs(IEnumerable<string> responseLines, string[] stockProfiles)
    {
        var args = responseLines.Select(line => line.Trim()).Select(arg =>
            arg.StartsWith('"') && arg.EndsWith('"') ? arg[1..^1] : arg).ToArray();
        if (!NativeAot || !args.Contains("-O") || args.Contains("--Os") != (Preference == "Size")
            || args.Contains("--Ot") != (Preference == "Speed"))
            throw new InvalidDataException("ILC optimization flags do not match the setup.");

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (args.Any(a => a.StartsWith('@') || (a.StartsWith("--mibc", StringComparison.OrdinalIgnoreCase)
            && !a.StartsWith("--mibc:", StringComparison.Ordinal))))
            throw new InvalidDataException("Unsupported indirect or noncanonical ILC profile argument.");
        string[] inputs = args.Where(a => a.StartsWith("--mibc:", StringComparison.Ordinal))
            .Select(a => a["--mibc:".Length..].Trim('"')).ToArray();
        if (inputs.Any(p => !Path.IsPathFullyQualified(p))
            || (StockPgo && stockProfiles.Length == 0)
            || !inputs.Order(comparer).SequenceEqual((StockPgo ? stockProfiles : []).Order(comparer), comparer))
            throw new InvalidDataException("ILC profile inputs do not match the stock profile policy.");
        return inputs;
    }
}

internal sealed record SetupOptions(string Repo, string Rid, string Output, SetupDefinition[] Setups,
    int Hosts, string Load, string Mode, int Repeats)
{
    public const string Usage = "setups <repo-root> <host-RID> <empty-output-directory> [--setups A,B,C,D,E,F] [--hosts 1] [--load busy] [--mode screening|full|publish-only] [--repeats 1]";

    public static SetupOptions Parse(string[] args)
    {
        if (args.Length < 3 || (args.Length - 3) % 2 != 0) throw new ArgumentException(Usage);
        Dictionary<string, string> switches = new();
        for (int i = 3; i < args.Length; i += 2)
            if (args[i] is not ("--setups" or "--hosts" or "--load" or "--mode" or "--repeats")
                || !switches.TryAdd(args[i], args[i + 1])) throw new ArgumentException(Usage);
        int hosts = int.Parse(switches.GetValueOrDefault("--hosts", "1"), CultureInfo.InvariantCulture);
        int repeats = int.Parse(switches.GetValueOrDefault("--repeats", "1"), CultureInfo.InvariantCulture);
        string mode = switches.GetValueOrDefault("--mode", "screening");
        if (hosts is not (0 or 1 or 10 or 30) || repeats < 1 || mode is not ("screening" or "full" or "publish-only")
            || (mode == "publish-only" && repeats != 1)) throw new ArgumentException(Usage);
        string load = switches.GetValueOrDefault("--load", "busy");
        _ = Workload.TaskCount(load);
        return new(Path.GetFullPath(args[0]), args[1], Path.GetFullPath(args[2]),
            SetupDefinition.Select(switches.GetValueOrDefault("--setups", "A,B,C,D,E,F")), hosts, load, mode, repeats);
    }
}
