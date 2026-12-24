using System.IO.Compression;
using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class SetupExperimentTests
{
    [Theory]
    [InlineData("A", false, false, "", false)]
    [InlineData("B", true, false, "", false)]
    [InlineData("C", true, false, "Size", false)]
    [InlineData("D", true, false, "Size", true)]
    [InlineData("E", true, false, "Speed", false)]
    [InlineData("F", true, false, "Speed", true)]
    [InlineData("G", false, true, "", false)]
    public void Matrix_controls_packaging_runtime_and_compilation(string id, bool aot, bool r2r,
        string preference, bool pgo)
    {
        var props = Assert.Single(SetupDefinition.Select(id)).Properties();
        Assert.Equal("false", props["PublishSingleFile"]);
        Assert.Equal("true", props["SelfContained"]);
        Assert.Equal("true", props["EventSourceSupport"]);
        Assert.Equal("false", props["ServerGarbageCollection"]);
        Assert.Equal("10.0.15", props["RuntimeFrameworkVersion"]);
        Assert.Equal(aot, bool.Parse(props["PublishAot"]));
        Assert.Equal(aot, bool.Parse(props["PublishTrimmed"]));
        Assert.Equal(aot ? "false" : null, props.GetValueOrDefault("TrimmerSingleWarn"));
        Assert.Equal(r2r, bool.Parse(props["PublishReadyToRun"]));
        Assert.Equal(!aot, bool.Parse(props["TieredPGO"]));
        Assert.Equal(preference, props["OptimizationPreference"]);
        Assert.Equal(pgo, bool.Parse(props["IlcPgoOptimize"]));
    }

    [Theory]
    [InlineData("A", "screening", 1, 2)]
    [InlineData("A", "screening", 5, 5)]
    [InlineData("A", "full", 1, 1)]
    [InlineData("A", "publish-only", 1, 0)]
    [InlineData("C", "screening", 1, 1)]
    public void Screening_repeats_the_selected_JIT_baseline_to_observe_noise(string id, string mode, int requested, int planned) =>
        Assert.Equal(planned, Assert.Single(SetupDefinition.Select(id)).PlannedRepeats(mode, requested));

    [Theory]
    [InlineData("A,A")]
    [InlineData("A,X")]
    [InlineData("A,")]
    public void Invalid_setup_lists_fail_before_publication(string value) =>
        Assert.Throws<ArgumentException>(() => SetupDefinition.Select(value));

    [Fact]
    public void Compiler_evidence_requires_the_actual_stock_profiles_and_matching_optimization()
    {
        var d = SetupDefinition.Select("D")[0];
        var c = SetupDefinition.Select("C")[0];
        string stock = Path.GetFullPath("stock profile.mibc");
        string custom = Path.GetFullPath("custom.mibc");
        d.VerifyCompilerInputs(["-O", "--Os", $"--mibc:{stock}"], [stock]);
        d.VerifyCompilerInputs(["-O", "--Os", $"\"--mibc:{stock}\""], [stock]);
        d.VerifyCompilerInputs(["-O", "--Os", $"--mibc:\"{stock}\""], [stock]);
        c.VerifyCompilerInputs(["-O", "--Os"], []);
        Assert.Throws<InvalidDataException>(() => c.VerifyCompilerInputs(["--Os"], []));
        Assert.Throws<InvalidDataException>(() => c.VerifyCompilerInputs(["-O", "--Os", "--mibc", custom], []));
        Assert.Throws<InvalidDataException>(() => c.VerifyCompilerInputs(["-O", "--Os", "@more.rsp"], []));
        Assert.Throws<InvalidDataException>(() => d.VerifyCompilerInputs(["-O", "--Os"], []));
        Assert.Throws<InvalidDataException>(() => d.VerifyCompilerInputs(["-O", "--Os", $"--mibc:{custom}"], [stock]));
        Assert.Throws<InvalidDataException>(() => c.VerifyCompilerInputs(["-O", "--Os", $"--mibc:{custom}"], []));
        Assert.Throws<InvalidDataException>(() => c.VerifyCompilerInputs(["-O", "--Ot"], []));
    }

    [Fact]
    public void Compiler_cache_and_stock_profiles_must_agree_with_the_pinned_archive()
    {
        string temp = Directory.CreateTempSubdirectory("lattice-test-pack-").FullName;
        try
        {
            string files = Path.Combine(temp, "contents");
            string ilc = Path.Combine(files, "tools", "ilc");
            string mibc = Path.Combine(files, "mibc");
            Directory.CreateDirectory(Path.GetDirectoryName(ilc)!);
            Directory.CreateDirectory(mibc);
            File.WriteAllText(ilc, "fixture compiler");
            File.WriteAllText(Path.Combine(mibc, "stock.mibc"), "fixture profile");
            string nupkg = Path.Combine(temp, "test.nupkg");
            ZipFile.CreateFromDirectory(files, nupkg);
            ZipFile.ExtractToDirectory(nupkg, temp);
            string expected = SetupEvidence.DescribeFile(nupkg, nupkg).Sha256;
            CompilerPack Read(string hash) => SetupEvidence.VerifyArchive("test", nupkg, hash, "test-restore-hash", "ilc");
            Assert.Single(Read(expected).StockProfiles);
            Assert.Throws<InvalidDataException>(() => Read("wrong hash"));
            string stray = Path.Combine(temp, "mibc", "unrelated.mibc");
            File.WriteAllText(stray, "unrelated");
            Assert.Throws<InvalidDataException>(() => Read(expected));
            File.Delete(stray);
            File.WriteAllText(Path.Combine(temp, "tools", "ilc"), "substituted compiler");
            Assert.Throws<InvalidDataException>(() => Read(expected));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public void Median_resists_outliers_and_averages_the_center_pair()
    {
        Assert.Equal(3, SetupComparison.Median([2, 500, 3]));
        Assert.Equal(5, SetupComparison.Median([7, 2, 3, 500]));
        Assert.Throws<ArgumentException>(() => SetupComparison.Median([]));
    }

    [Theory]
    [InlineData("COMPlus_gcServer", true)]
    [InlineData("DOTNET_TieredPGO", true)]
    [InlineData("DOTNET_TC_QuickJit", true)]
    [InlineData("DOTNET_PROCESSOR_COUNT", true)]
    [InlineData("DOTNET_ROOT", false)]
    [InlineData("CI", false)]
    public void Inherited_runtime_controls_are_detected_without_capturing_values(string name, bool present) =>
        Assert.Equal(present, SetupExperiment.IsRuntimeOverride(name));

    [Fact]
    public void Build_outputs_cannot_fall_under_source_globs()
    {
        var root = Path.Combine(Path.GetTempPath(), "Lattice");
        Assert.Throws<ArgumentException>(() => SetupExperiment.RequireSeparateOutput(root, root));
        Assert.Throws<ArgumentException>(() => SetupExperiment.RequireSeparateOutput(root, Path.Combine(root, "src", "experiment")));
        SetupExperiment.RequireSeparateOutput(root, root + "-evidence");
    }

    [Fact]
    public void Parser_preserves_repeat_shape_and_rejects_ambiguous_options()
    {
        string[] start = [".", "win-x64", "build-evidence"];
        var options = SetupOptions.Parse([.. start, "--setups", "C,A", "--hosts", "10", "--repeats", "3"]);
        Assert.Equal(new[] { "C", "A" }, options.Setups.Select(s => s.Id));
        Assert.Equal(10, options.Hosts);
        Assert.Equal(3, options.Repeats);
        Assert.Throws<ArgumentException>(() => SetupOptions.Parse([.. start, "--hosts", "1", "--hosts", "10"]));
        Assert.Throws<ArgumentException>(() => SetupOptions.Parse([.. start, "--mode", "publish-only", "--repeats", "2"]));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(12345L, 12345L)]
    public void Unsupported_private_bytes_are_absent(long reported, long? expected) =>
        Assert.Equal(expected, SetupComparison.PrivateBytes(reported));
}
