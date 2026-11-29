using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Lattice.App.Views;
using Lattice.FontReadout;
using Xunit;

namespace Lattice.VisualTests;

public class FontReadoutTests
{
    [Fact]
    public void No_arguments_leaves_expectation_unregistered() =>
        Assert.Null(ReadoutFormat.ParseExpected([]));

    [Fact]
    public void Expect_accepts_a_family_with_spaces() =>
        Assert.Equal("Microsoft YaHei UI", ReadoutFormat.ParseExpected(["--expect", "Microsoft YaHei UI"]));

    [Theory]
    [InlineData("--expect")]
    [InlineData("--expect", "")]
    [InlineData("--expect", "  ")]
    [InlineData("--unknown", "Inter")]
    [InlineData("Inter")]
    [InlineData("--expect", "Inter", "extra")]
    public void Malformed_arguments_fail_with_usage(params string[] args) =>
        Assert.Contains("--expect <family>", Assert.Throws<ArgumentException>(
            () => ReadoutFormat.ParseExpected(args)).Message);

    [Theory]
    [InlineData("Inter", null, false)]
    [InlineData("Segoe UI", "Segoe UI", false)]
    [InlineData("Helvetica", null, true)]
    [InlineData("Helvetica", "Helvetica", true)]
    public void Valid_default_passes(string resolved, string? expected, bool isMacOS) =>
        Assert.Null(ReadoutFormat.CheckExpected(resolved, expected, isMacOS));

    [Theory]
    [InlineData("Inter", "Segoe UI", false)]
    [InlineData("segoe ui", "Segoe UI", false)]
    [InlineData("Helvetica", "Inter", true)]
    public void Changed_default_fails_naming_both_families(string resolved, string expected, bool isMacOS)
    {
        string? error = ReadoutFormat.CheckExpected(resolved, expected, isMacOS);
        Assert.NotNull(error);
        Assert.Contains(resolved, error);
        Assert.Contains(expected, error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Inter")]
    public void MacOS_requires_Helvetica_even_without_a_registered_expectation(string? expected)
    {
        string? error = ReadoutFormat.CheckExpected("Inter", expected, true);
        Assert.NotNull(error);
        Assert.Contains("Helvetica", error);
        Assert.Contains("Inter", error);
    }

    [Fact]
    public void Manifest_preserves_alias_resolution_and_all_unrounded_metrics_in_invariant_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var rows = new[]
            {
                new MetricsRow("Face", 11, -10.123456789, 2.25, 0.125, 8.75),
                new MetricsRow("Face", 12, -11.5, 3, 0, 9.125),
                new MetricsRow("Face", 13, -12.5, 3.25, 0.5, 10),
            };
            string[] expected =
            [
                "defaultFontFamily\t$Default", "resolvedFamily\tFace", "skiaDefaultFamily\tSkia Face",
                "family\tsize\tA\tD\tgap\tC",
                "Face\t11\t10.123456789\t2.25\t0.125\t8.75",
                "Face\t12\t11.5\t3\t0\t9.125",
                "Face\t13\t12.5\t3.25\t0.5\t10",
            ];
            Assert.Equal(string.Join(Environment.NewLine, expected) + Environment.NewLine,
                ReadoutFormat.Manifest("$Default", "Face", "Skia Face", rows));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [AvaloniaTheory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public void Adapter_exposes_a_nonzero_gap_from_an_exact_named_probe(double size)
    {
        // Required faces (including gap) use RegisteredFontTests' single requirement policy.
        // The system UI alias is census-only: System Font and its .SF NS stream are different
        // names on macOS. Never route that alias through an exact-family agreement assertion.
        // These explicit named probes also catch a reader that always returns a zero gap.
        int probes = 0;
        foreach (string family in new[] { "Arial", "Liberation Sans" })
        {
            if (InkAlignment.Resolve(family) is not { } resolved) continue;
            Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(resolved), out var face));
            Assert.Equal(family, face.FamilyName);
            var actual = FaceMetricsSource.Read(face, size);
            Assert.True(actual.IsOk);
            var expected = FaceMetricsOracle.Read(face, size);
            Assert.True(expected.Gap > 0, $"{family} {size}px must exercise a nonzero gap.");
            Assert.Equal(expected.Gap, actual.ResultValue.Gap, 1e-6);
            probes++;
        }
        Assert.SkipWhen(probes == 0, "Neither exact-named nonzero-gap probe is present.");
    }
}
