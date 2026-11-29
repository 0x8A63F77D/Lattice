using System.Runtime.InteropServices;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using SkiaSharp;
using Xunit;

namespace Lattice.VisualTests;

public class FontDiagnosticsTests
{
    [Fact]
    public void Related_system_families_include_every_name_containing_the_first_token()
    {
        string description = FaceMetricsOracle.DescribeSystemFamilies("PingFang SC",
            ["PingFang TC", "Unrelated", "Vendor PingFang Alternate", "PingFang SC", "PINGFANG HK"]);

        Assert.Equal("system families containing 'PingFang': " +
            "[PINGFANG HK, PingFang SC, PingFang TC, Vendor PingFang Alternate]", description);
    }

    private static GlyphTypeface Inter(FontWeight weight)
    {
        Assert.True(FontManager.Current.TryGetGlyphTypeface(
            new Typeface(new FontFamily("Inter"), weight: weight), out var face));
        Assert.Equal("Inter", face.FamilyName);
        return face;
    }

    private static SKData StreamData(GlyphTypeface face)
    {
        Assert.True(face.PlatformTypeface.TryGetStream(out var stream));
        using var copy = new MemoryStream();
        using (stream) stream.CopyTo(copy);
        return SKData.CreateCopy(copy.ToArray());
    }

    [AvaloniaFact]
    public void Unmatched_stream_lists_every_member_and_related_system_family_then_fails()
    {
        var requested = Inter(FontWeight.Normal);
        using var data = StreamData(Inter(FontWeight.Bold));
        using var member = SKTypeface.FromData(data, 0);
        Assert.NotNull(member);
        Assert.NotEqual((int)requested.Weight, member.FontWeight);

        var error = Assert.Throws<InvalidOperationException>(() =>
            FaceMetricsOracle.OpenTypeface(requested, data,
                () => ["Inter", "Inter Display", "INTER Optical", "Unrelated"]));

        Assert.Contains("found 0", error.Message);
        // Check the actual stream member's identity, including its index, rather than guessing
        // which weight a platform should expose for a registered family.
        Assert.Contains($"stream[0]: family={member.FamilyName}; weight={member.FontWeight}; " +
            $"width={member.FontWidth}; slant={member.FontSlant}", error.Message);
        Assert.Contains("system families containing 'Inter': [Inter, Inter Display, INTER Optical]", error.Message);
        Assert.DoesNotContain("Unrelated", error.Message);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Census_file_survives_oracle_or_presence_failure(bool oracleFails)
    {
        const string missing = "Inter Missing Fixture";
        const string diagnostic = "stream[0]: family=Inter; weight=700; width=5; slant=Upright";
        var faces = new Dictionary<string, GlyphTypeface?>
        {
            ["Inter"] = Inter(FontWeight.Normal),
            [missing] = null,
        };
        RegisteredFont[] registrations =
        [
            new("Inter", FontRole.LatinPinned, [OSPlatform.Windows], "embedded fixture"),
            new(missing, FontRole.Cjk, [OSPlatform.Windows], "absent fixture"),
        ];
        string directory = Path.Combine("artifacts", "font-diagnostic-tests", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "windows.tsv");
        try
        {
            var error = Record.Exception(() => RegisteredFontTests.WriteManifestAndAssert(
                faces, registrations, OSPlatform.Windows,
                (face, size) => oracleFails
                    ? throw new InvalidOperationException("Unmatched face\n" + diagnostic)
                    : new OracleFaceMetrics(-10, 3, 0, 8),
                manifest =>
                {
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(path, manifest);
                }));

            Assert.NotNull(error);
            Assert.True(File.Exists(path), "The census must be on disk before a failing assertion escapes.");
            string manifest = File.ReadAllText(path);
            string[] lines = manifest.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.EndsWith("\tcandidates", lines[0]);
            Assert.All(lines, line => Assert.Equal(11, line.Split('\t').Length));
            string absent = Assert.Single(lines.Where(line => line.StartsWith(missing + "\t")));
            Assert.Contains("\tABSENT\t", absent);
            Assert.Contains("system families containing 'Inter':", absent);
            if (oracleFails)
            {
                Assert.Contains("\tMISMATCH\t", manifest);
                Assert.Contains(diagnostic, manifest);
                Assert.Contains(diagnostic, error.Message);
            }
            else
            {
                Assert.Contains("\tPRESENT\t", manifest);
                Assert.Contains(missing, error.Message);
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }
}
