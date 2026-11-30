using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Lattice.Tests;
using Xunit;

namespace Lattice.VisualTests;

public class HanCoverageTests
{
    [Fact]
    public void Full_glyph_map_has_no_missing_reference_ideographs() =>
        Assert.Empty(HanCoverage.MissingReferenceIdeographs(_ => 42));

    [Theory]
    [InlineData(0x8FD0, "运")]
    [InlineData(0x884C, "行")]
    [InlineData(0x4E2D, "中")]
    public void Every_reference_ideograph_is_required(int missingCodepoint, string missing) =>
        Assert.Equal([missing], HanCoverage.MissingReferenceIdeographs(codepoint =>
            codepoint == missingCodepoint ? (ushort)0 : (ushort)42));

    [Fact]
    public void Empty_glyph_map_reports_the_whole_reference() =>
        Assert.Equal(["运", "行", "中"], HanCoverage.MissingReferenceIdeographs(_ => 0));

    [Theory]
    [InlineData("windows-latest")]
    [InlineData("macos-latest")]
    [InlineData("ubuntu-latest")]
    public void Missing_Han_fails_naming_leg_face_and_missing_ideograph(string leg)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            HanCoverage.RequireReferenceCoverage(leg, "Expected Localized Face",
                codepoint => codepoint == 0x4E2D ? (ushort)0 : (ushort)42));
        Assert.Contains(leg, error.Message);
        Assert.Contains("Expected Localized Face", error.Message);
        Assert.Contains("中", error.Message);
    }

    [Fact]
    public void Complete_Han_is_allowed_before_a_zh_row() =>
        HanCoverage.RequireReferenceCoverage("fixture-leg", "Han fixture", _ => 42);

    [AvaloniaFact]
    public void Latin_primary_is_a_failure_instead_of_a_vacuous_zh_band()
    {
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface("Inter"), out var face));
        var error = Assert.Throws<InvalidOperationException>(() =>
            HanCoverage.RequireReferenceCoverage("fixture-leg", face));
        Assert.Contains("fixture-leg", error.Message);
        Assert.Contains("Inter", error.Message);
        Assert.Contains("运行中", error.Message);
    }
}
