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

    internal static void AssertPresence(RegisteredFont font, GlyphTypeface? face, OSPlatform platform)
    {
        if (font.RequiredOn.Contains(platform))
            Assert.True(face is not null && face.FamilyName == font.Family,
                $"Required font {font.Family} is ABSENT on {platform} (source: {font.Source}).");
    }

    [AvaloniaFact]
    public void Registered_presence_and_coverage_manifest()
    {
        var faces = Families.ToDictionary(family => family, Resolve, StringComparer.Ordinal);
        var lines = new List<string> { "family\tsize\tA\tD\tgap\tC\tstatus\trole\trequiredOn\tsource" };
        foreach (var (family, face) in faces)
        {
            var registration = RegisteredFonts.All.SingleOrDefault(font => font.Family == family);
            string role = registration?.Role.ToString() ?? "Probe";
            string requiredOn = registration is null ? "-" : string.Join(",", registration.RequiredOn);
            string source = registration?.Source ?? "host probe";
            if (face is null)
                lines.Add($"{family}\t-\t-\t-\t-\t-\tABSENT\t{role}\t{requiredOn}\t{source}");
            else
                foreach (int size in Sizes)
                {
                    var metrics = FaceMetricsOracle.Read(face, size);
                    lines.Add(string.Create(CultureInfo.InvariantCulture,
                        $"{family}\t{size}\t{Math.Abs(metrics.Ascent):R}\t{Math.Abs(metrics.Descent):R}\t{metrics.Gap:R}\t{metrics.CapHeight:R}\tPRESENT\t{role}\t{requiredOn}\t{source}"));
                }
        }

        // Emit the entire census before asserting requirements, so failure still leaves evidence.
        string manifest = string.Join(Environment.NewLine, lines) + Environment.NewLine;
        output.WriteLine(manifest);
        string? directory = Environment.GetEnvironmentVariable("LATTICE_FONT_MANIFEST_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
            string os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
            File.WriteAllText(Path.Combine(directory, $"{os}.tsv"), manifest);
        }

        Assert.All(RegisteredFonts.All, font => AssertPresence(font, faces[font.Family], CurrentPlatform));
    }

    [AvaloniaTheory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public void Production_metrics_agree_with_the_independent_oracle(double size)
    {
        foreach (string family in Families)
        {
            var face = Resolve(family);
            if (face is null)
            {
                output.WriteLine($"ABSENT: {family}; recorded in the coverage manifest.");
                continue;
            }

            var expected = FaceMetricsOracle.Read(face, size);
            var result = FaceMetricsSource.Read(face, size);
            Assert.True(result.IsOk, result.IsError ? $"{family}: {result.ErrorValue}" : "");
            var actual = result.ResultValue;
            Assert.Equal(face.FamilyName, actual.Family);
            AssertMetric(family, size, "A", Math.Abs(expected.Ascent), Math.Abs(actual.Ascent));
            AssertMetric(family, size, "D", Math.Abs(expected.Descent), Math.Abs(actual.Descent));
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
