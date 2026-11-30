using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Lattice.App.Views;
using Xunit;

namespace Lattice.VisualTests;

public class RegisteredFontTests(ITestOutputHelper output)
{
    private static readonly int[] Sizes = [11, 12, 13];

    private static readonly string[] Families = RegisteredFonts.All.Select(font => font.Family)
        .Concat(InkAlignment.FamilyNames).Concat(["DejaVu Sans", "Liberation Sans"])
        .Distinct(StringComparer.Ordinal).ToArray();

    private static OSPlatform CurrentPlatform => OperatingSystem.IsWindows() ? OSPlatform.Windows
        : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux;

    // Preserve InkAlignment.Resolve's special handling of platform aliases, then verify the actual
    // face. Registered family names require equality; a default substituted for a name is absent.
    private static GlyphTypeface? Resolve(string family)
    {
        var resolved = InkAlignment.Resolve(family);
        return resolved is not null
            && FontManager.Current.TryGetGlyphTypeface(new Typeface(resolved), out var face)
            ? face : null;
    }

    private static bool IsRequired(RegisteredFont? font, OSPlatform platform) =>
        font is not null && font.Role != FontRole.Probe && font.RequiredOn.Contains(platform);

    internal static void AssertPresence(RegisteredFont font, GlyphTypeface? face, OSPlatform platform)
    {
        if (IsRequired(font, platform))
            Assert.True(face is not null && face.FamilyName == font.Family,
                $"Required font {font.Family} is ABSENT on {platform} (source: {font.Source}).");
    }

    [AvaloniaFact]
    public void Registered_presence_and_coverage_manifest()
    {
        var faces = Families.ToDictionary(family => family, Resolve, StringComparer.Ordinal);
        WriteManifestAndAssert(faces, RegisteredFonts.All, CurrentPlatform, FaceMetricsOracle.Read, WriteManifest);
    }

    internal static void WriteManifestAndAssert(IReadOnlyDictionary<string, GlyphTypeface?> faces,
        IReadOnlyList<RegisteredFont> registrations, OSPlatform platform,
        Func<GlyphTypeface, double, OracleFaceMetrics> readMetrics, Action<string> writeManifest)
    {
        var lines = new List<string> { "family\tsize\tA\tD\tgap\tC\tstatus\trole\trequiredOn\tsource\tcandidates" };
        var mismatches = new List<string>();
        foreach (var (family, face) in faces)
        {
            var registration = registrations.SingleOrDefault(font => font.Family == family);
            string role = (registration?.Role ?? FontRole.Probe).ToString();
            string requiredOn = registration is null || registration.RequiredOn.Length == 0
                ? "-" : string.Join(",", registration.RequiredOn);
            string source = registration?.Source ?? "host probe";
            if (face is null)
                lines.Add($"{family}\t-\t-\t-\t-\t-\tABSENT\t{role}\t{requiredOn}\t{source}\t" +
                    Cell(FaceMetricsOracle.DescribeSystemFamilies(family)));
            else
                try
                {
                    foreach (int size in Sizes)
                    {
                        var metrics = readMetrics(face, size);
                        lines.Add(string.Create(CultureInfo.InvariantCulture,
                            $"{family}\t{size}\t{Math.Abs(metrics.Ascent):R}\t{Math.Abs(metrics.Descent):R}\t{metrics.Gap:R}\t{metrics.CapHeight:R}\tPRESENT\t{role}\t{requiredOn}\t{source} (oracle: {metrics.Source})\t-"));
                    }
                }
                catch (InvalidOperationException error)
                {
                    // Every unreadable row remains evidence; only this platform's required faces gate.
                    if (IsRequired(registration, platform))
                        mismatches.Add($"{family}: {error.Message}");
                    lines.Add($"{family}\t-\t-\t-\t-\t-\tMISMATCH\t{role}\t{requiredOn}\t{source}\t" +
                        Cell(error.Message));
                }
        }

        // Emit the entire census before asserting requirements, so failure still leaves evidence.
        string manifest = string.Join(Environment.NewLine, lines) + Environment.NewLine;
        writeManifest(manifest);
        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        Assert.All(registrations, font => AssertPresence(font, faces[font.Family], platform));
    }

    private static string Cell(string text) => text.Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");

    private void WriteManifest(string manifest)
    {
        output.WriteLine(manifest);
        string? directory = Environment.GetEnvironmentVariable("LATTICE_FONT_MANIFEST_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
            string os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
            File.WriteAllText(Path.Combine(directory, $"{os}.tsv"), manifest);
        }
    }

    [AvaloniaTheory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public void Production_metrics_agree_with_the_independent_oracle(double size)
    {
        // xUnit does not order this theory after the census test. Each entry point emits its own
        // complete census before any oracle/presence assertion can escape.
        Registered_presence_and_coverage_manifest();
        var faces = Families.ToDictionary(family => family, Resolve, StringComparer.Ordinal);
        AssertRequiredMetrics(faces, RegisteredFonts.All, CurrentPlatform, size, FaceMetricsOracle.Read);
    }

    internal static void AssertRequiredMetrics(IReadOnlyDictionary<string, GlyphTypeface?> faces,
        IReadOnlyList<RegisteredFont> registrations, OSPlatform platform, double size,
        Func<GlyphTypeface, double, OracleFaceMetrics> readMetrics)
    {
        foreach (var registration in registrations.Where(font => IsRequired(font, platform)))
        {
            string family = registration.Family;
            var face = faces[family];
            AssertPresence(registration, face, platform);
            Assert.NotNull(face);

            var expected = readMetrics(face, size);
            var result = FaceMetricsSource.Read(face, size);
            Assert.True(result.IsOk, result.IsError ? $"{family}: {result.ErrorValue}" : "");
            var actual = result.ResultValue;
            Assert.Equal(face.FamilyName, actual.Family);
            AssertMetric(family, size, "A", Math.Abs(expected.Ascent), Math.Abs(actual.Ascent));
            AssertMetric(family, size, "D", Math.Abs(expected.Descent), Math.Abs(actual.Descent));
            AssertMetric(family, size, "gap", expected.Gap, actual.Gap);
            AssertMetric(family, size, "C", expected.CapHeight, actual.CapHeight);
        }
    }

    private static void AssertMetric(string family, double size, string metric, double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= 1e-6,
            $"{family} {size}px {metric}: oracle={expected:R}, production={actual:R} (tolerance 1e-6).");

    [AvaloniaTheory]
    [InlineData("WINDOWS")]
    [InlineData("LINUX")]
    [InlineData("OSX")]
    public void Missing_required_face_fails_naming_the_face(string platformName)
    {
        var platform = OSPlatform.Create(platformName);
        var registration = new RegisteredFont("Lattice Nonexistent Family 7f3a", FontRole.Cjk,
            [platform], "presence-policy fixture");
        var face = Resolve(registration.Family);
        Assert.Null(face);
        var error = Assert.Throws<Xunit.Sdk.TrueException>(() => AssertPresence(registration, face, platform));
        Assert.Contains(registration.Family, error.Message);
    }

    [AvaloniaFact]
    public void Absent_face_is_optional_on_other_platforms()
    {
        var registration = new RegisteredFont("Lattice Nonexistent Family 7f3a", FontRole.Cjk,
            [OSPlatform.OSX], "presence-policy fixture");
        AssertPresence(registration, Resolve(registration.Family), OSPlatform.Windows);
    }
}
