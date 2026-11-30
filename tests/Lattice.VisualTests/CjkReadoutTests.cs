using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Lattice.FontReadout;
using Lattice.Tests;
using SkiaSharp;
using Xunit;

namespace Lattice.VisualTests;

public class CjkReadoutTests
{
    [Fact]
    public void Manifest_records_covered_and_missing_faces_without_hiding_absence()
    {
        CjkFallbackRow[] rows =
        [
            new("Inter", "zh-CN", "Han face", []),
            new("Runtime face", "en-US", "Latin face", ["行", "中"]),
            new("Inter", "en-US", "ABSENT", ["运", "行", "中"]),
        ];
        string[] expected =
        [
            "primary\tculture\treference\tresolvedFamily\tcoversReference\tmissingIdeographs",
            "Inter\tzh-CN\t运行中\tHan face\tYES\t-",
            "Runtime face\ten-US\t运行中\tLatin face\tNO\t行中",
            "Inter\ten-US\t运行中\tABSENT\tNO\t运行中",
        ];
        Assert.Equal(string.Join(Environment.NewLine, expected) + Environment.NewLine, CjkReadout.Manifest(rows));
    }

    [AvaloniaTheory]
    [InlineData("Inter", "en-US")]
    [InlineData("Inter", "zh-CN")]
    [InlineData("$Default", "en-US")]
    [InlineData("$Default", "zh-CN")]
    public void Readout_reports_shaped_fallback_and_its_actual_glyph_coverage(string primary, string cultureName)
    {
        var family = ProbeFamily(primary);
        var culture = CultureInfo.GetCultureInfo(cultureName);
        AssertReadout(family, culture);
    }

    [AvaloniaFact]
    public void Readout_keeps_each_primary_and_culture_probe_independent()
    {
        // Mirror the tool's sequence, then reverse it: no earlier probe may select a later face.
        // $Default is resolved by the unpinned worker, not this visual host's fonts:Inter alias.
        foreach (var primary in new[] { ProbeFamily("Inter"), ProbeFamily("$Default") })
        foreach (string culture in new[] { "en-US", "zh-CN", "zh-CN", "en-US" })
            AssertReadout(primary, CultureInfo.GetCultureInfo(culture));
    }

    private static FontFamily ProbeFamily(string primary) => primary == "Inter"
        ? new FontFamily("avares://Avalonia.Fonts.Inter/Assets#Inter") : new FontFamily(primary);

    private static void AssertReadout(FontFamily family, CultureInfo culture)
    {
        var rows = CjkReadout.Read(family, culture);
        Assert.NotEmpty(rows);
        // Go straight to the platform: Avalonia's loaded-family cache must not supply the oracle
        // after the readout has populated that cache with a potentially wrong-culture fallback.
        // The worker's $Default is Skia's runtime default; the visual host pins its own to Inter.
        // This also preserves the right missing-glyph result on a host without any Han fallback.
        string primaryFamily = family.Name == "$Default" ? SKTypeface.Default.FamilyName
            : new Typeface(family).GlyphTypeface.FamilyName;
        var expectedFamilies = HanCoverage.ReferenceText.EnumerateRunes().Select(rune =>
        {
            using var match = SKFontManager.Default.MatchCharacter(primaryFamily, SKFontStyle.Normal,
                [culture.Name], rune.Value);
            return match?.FamilyName ?? primaryFamily;
        }).Distinct().Order().ToArray();
        Assert.Equal(expectedFamilies, rows.Select(row => row.ResolvedFamily).Distinct().Order().ToArray());
        foreach (var row in rows)
        {
            Assert.Equal(family.Name, row.Primary);
            Assert.Equal(culture.Name, row.Culture);
            var face = new Typeface(row.ResolvedFamily).GlyphTypeface;
            var expectedMissing = HanCoverage.ReferenceText.EnumerateRunes()
                .Where(rune => face.CharacterToGlyphMap.GetGlyph(rune.Value) == 0).Select(rune => rune.ToString()).ToArray();
            Assert.Equal(expectedMissing, row.MissingIdeographs);
        }
    }
}
