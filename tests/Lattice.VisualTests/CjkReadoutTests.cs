using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Lattice.FontReadout;
using Lattice.Tests;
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
        var family = new FontFamily(primary);
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var rows = CjkReadout.Read(family, culture);
        Assert.NotEmpty(rows);
        // Independent lookup path: the readout shapes text; this asks the font manager per ideograph.
        var expectedFamilies = HanCoverage.ReferenceText.EnumerateRunes().Select(rune =>
        {
            return FontManager.Current.TryMatchCharacter(rune.Value, FontStyle.Normal, FontWeight.Normal,
                FontStretch.Normal, family, culture, out var match) ? match.GlyphTypeface.FamilyName
                : new Typeface(family).GlyphTypeface.FamilyName;
        }).Distinct().Order().ToArray();
        Assert.Equal(expectedFamilies, rows.Select(row => row.ResolvedFamily).Distinct().Order().ToArray());
        foreach (var row in rows)
        {
            Assert.Equal(primary, row.Primary);
            Assert.Equal(cultureName, row.Culture);
            var face = new Typeface(row.ResolvedFamily).GlyphTypeface;
            var expectedMissing = HanCoverage.ReferenceText.EnumerateRunes()
                .Where(rune => face.CharacterToGlyphMap.GetGlyph(rune.Value) == 0).Select(rune => rune.ToString()).ToArray();
            Assert.Equal(expectedMissing, row.MissingIdeographs);
        }
    }
}
