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

    private static GlyphTypeface Inter(FontWeight weight, FontStyle style = FontStyle.Normal)
    {
        Assert.True(FontManager.Current.TryGetGlyphTypeface(
            new Typeface(new FontFamily("Inter"), weight: weight, style: style), out var face));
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
    public void Unloadable_stream_uses_the_exact_system_face_and_records_the_route()
    {
        var requested = Inter(FontWeight.Normal);
        using var data = SKData.CreateCopy(new byte[] { 1, 2, 3 });
        using var fixture = StreamData(requested);
        int calls = 0;
        using var actual = FaceMetricsOracle.OpenTypeface(requested, data, () => [], out var source,
            (family, style) =>
            {
                calls++;
                Assert.Equal(requested.FamilyName, family);
                Assert.Equal((int)requested.Weight, style.Weight);
                Assert.Equal((int)requested.Stretch, style.Width);
                Assert.Equal(SKFontStyleSlant.Upright, style.Slant);
                return SKTypeface.FromData(fixture, 0);
            });

        Assert.Equal(1, calls);
        Assert.Equal(requested.FamilyName, actual.FamilyName);
        Assert.Equal("SKFontManager", source);
    }

    [AvaloniaFact]
    public void System_fallback_rejects_a_substituted_family_even_with_the_exact_style()
    {
        var requested = Inter(FontWeight.Normal);
        using var data = SKData.CreateCopy(new byte[] { 1, 2, 3 });
        using var style = new SKFontStyle((int)requested.Weight, (int)requested.Stretch, SKFontStyleSlant.Upright);
        string otherFamily = SKFontManager.Default.FontFamilies.First(family =>
        {
            using var candidate = SKFontManager.Default.MatchFamily(family, style);
            return candidate is not null && candidate.FamilyName != requested.FamilyName
                && candidate.FontWeight == style.Weight && candidate.FontWidth == style.Width
                && candidate.FontSlant == style.Slant;
        });
        using var fixture = SKFontManager.Default.MatchFamily(otherFamily, style);
        Assert.NotNull(fixture);

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            using var unexpected = FaceMetricsOracle.OpenTypeface(requested, data,
                () => ["Inter", "Inter Display"], out _,
                (_, requestedStyle) => SKFontManager.Default.MatchFamily(otherFamily, requestedStyle));
        });

        Assert.Contains($"SKFontManager: family={fixture.FamilyName}; weight={fixture.FontWeight}; " +
            $"width={fixture.FontWidth}; slant={fixture.FontSlant}", error.Message);
        Assert.Contains("Candidates:", error.Message);
        Assert.Contains("system families containing 'Inter': [Inter, Inter Display]", error.Message);
    }

    [AvaloniaTheory]
    [InlineData(FontWeight.Bold, FontStyle.Normal)]
    [InlineData(FontWeight.Normal, FontStyle.Italic)]
    public void System_fallback_rejects_a_nearest_style_in_the_same_family(FontWeight weight, FontStyle style)
    {
        var requested = Inter(weight, style);
        using var data = SKData.CreateCopy(new byte[] { 1, 2, 3 });
        using var fixture = StreamData(Inter(FontWeight.Normal));
        using var member = SKTypeface.FromData(fixture, 0);
        Assert.NotNull(member);
        Assert.Equal(requested.FamilyName, member.FamilyName);
        Assert.True(member.FontWeight != (int)requested.Weight ||
            member.FontSlant != (style == FontStyle.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright));

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            using var unexpected = FaceMetricsOracle.OpenTypeface(requested, data, () => ["Inter"], out _,
                (_, _) => SKTypeface.FromData(fixture, 0));
        });

        Assert.Contains($"SKFontManager: family=Inter; weight={member.FontWeight}; " +
            $"width={member.FontWidth}; slant={member.FontSlant}", error.Message);
    }

    [AvaloniaFact]
    public void System_fallback_with_no_candidate_keeps_the_failure_diagnostics()
    {
        var requested = Inter(FontWeight.Normal);
        using var data = SKData.CreateCopy(new byte[] { 1, 2, 3 });
        var error = Assert.Throws<InvalidOperationException>(() =>
            FaceMetricsOracle.OpenTypeface(requested, data, () => ["Inter"], out _, (_, _) => null));

        Assert.Contains("found 0", error.Message);
        Assert.Contains("Candidates: SKFontManager: no face", error.Message);
        Assert.Contains("system families containing 'Inter': [Inter]", error.Message);
    }

    [AvaloniaFact]
    public void Loadable_exact_stream_is_preferred_and_records_the_stream_route()
    {
        var requested = Inter(FontWeight.Normal);
        using var data = StreamData(requested);
        using var actual = FaceMetricsOracle.OpenTypeface(requested, data, () => [], out var source,
            (_, _) => throw new Xunit.Sdk.XunitException("An exact stream must not use the fallback."));

        Assert.Equal(requested.FamilyName, actual.FamilyName);
        Assert.Equal("stream", source);
        Assert.Equal("stream", FaceMetricsOracle.Read(requested, 11).Source);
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
                () => ["Inter", "Inter Display", "INTER Optical", "Unrelated"], out _,
                (_, _) => throw new Xunit.Sdk.XunitException("A loadable stream must not use the fallback.")));

        Assert.Contains("found 0", error.Message);
        // Check the actual stream member's identity, including its index, rather than guessing
        // which weight a platform should expose for a registered family.
        Assert.Contains($"stream[0]: family={member.FamilyName}; weight={member.FontWeight}; " +
            $"width={member.FontWidth}; slant={member.FontSlant}", error.Message);
        Assert.Contains("system families containing 'Inter': [Inter, Inter Display, INTER Optical]", error.Message);
        Assert.DoesNotContain("Unrelated", error.Message);
    }

    [AvaloniaTheory]
    [InlineData("stream")]
    [InlineData("SKFontManager")]
    public void Census_source_records_the_oracle_route(string route)
    {
        var face = Inter(FontWeight.Normal);
        var faces = new Dictionary<string, GlyphTypeface?> { ["Inter"] = face };
        RegisteredFont[] registrations =
            [new("Inter", FontRole.LatinPinned, [OSPlatform.Windows], "embedded fixture")];
        string? manifest = null;

        RegisteredFontTests.WriteManifestAndAssert(faces, registrations, OSPlatform.Windows,
            (_, _) => new OracleFaceMetrics(-10, 3, 0, 8, route), text => manifest = text);

        Assert.NotNull(manifest);
        var rows = manifest.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.All(rows, row => Assert.Equal($"embedded fixture (oracle: {route})", row.Split('\t')[9]));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unreadable_probe_is_informational_in_both_entry_points(bool compareMetrics)
    {
        const string family = "Inter";
        const string diagnostic = "Expected exactly one stream member for System Font; found 0. Candidates: family=.SF NS";
        var faces = new Dictionary<string, GlyphTypeface?> { [family] = Inter(FontWeight.Normal) };
        string? manifest = null;

        var error = Record.Exception(() =>
        {
            if (compareMetrics)
                RegisteredFontTests.AssertRequiredMetrics(faces, [], OSPlatform.Windows, 12,
                    (_, _) => throw new InvalidOperationException(diagnostic));
            else
                RegisteredFontTests.WriteManifestAndAssert(faces, [], OSPlatform.Windows,
                    (_, _) => throw new InvalidOperationException(diagnostic), text => manifest = text);
        });

        Assert.Null(error);
        if (!compareMetrics)
        {
            Assert.NotNull(manifest);
            Assert.Contains("\tMISMATCH\tProbe\t-\thost probe\t" + diagnostic, manifest);
        }
    }

    [AvaloniaFact]
    public void Required_face_gap_disagreement_fails_the_registered_metrics_gate()
    {
        var face = Inter(FontWeight.Normal);
        var faces = new Dictionary<string, GlyphTypeface?> { ["Inter"] = face };
        RegisteredFont[] registrations =
            [new("Inter", FontRole.LatinPinned, [OSPlatform.Windows], "required fixture")];

        var error = Assert.Throws<Xunit.Sdk.TrueException>(() =>
            RegisteredFontTests.AssertRequiredMetrics(faces, registrations, OSPlatform.Windows, 12,
                (requested, size) => FaceMetricsOracle.Read(requested, size) with { Gap = 1 }));

        Assert.Contains("Inter 12px gap:", error.Message);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unreadable_required_face_still_fails_in_both_entry_points(bool compareMetrics)
    {
        const string diagnostic = "Expected exactly one stream member for Inter; found 0. Candidates: wrong weight";
        var faces = new Dictionary<string, GlyphTypeface?> { ["Inter"] = Inter(FontWeight.Normal) };
        RegisteredFont[] registrations =
            [new("Inter", FontRole.LatinPinned, [OSPlatform.Windows], "required fixture")];
        string? manifest = null;

        var error = Record.Exception(() =>
        {
            if (compareMetrics)
                RegisteredFontTests.AssertRequiredMetrics(faces, registrations, OSPlatform.Windows, 12,
                    (_, _) => throw new InvalidOperationException(diagnostic));
            else
                RegisteredFontTests.WriteManifestAndAssert(faces, registrations, OSPlatform.Windows,
                    (_, _) => throw new InvalidOperationException(diagnostic), text => manifest = text);
        });

        Assert.NotNull(error);
        Assert.Contains(diagnostic, error.Message);
        if (!compareMetrics)
        {
            Assert.NotNull(manifest);
            Assert.Contains("\tMISMATCH\tLatinPinned\tWINDOWS\trequired fixture\t" + diagnostic, manifest);
        }
    }

    [AvaloniaTheory]
    [InlineData(false, "Probe")]
    [InlineData(true, "Probe")]
    [InlineData(false, "Optional")]
    [InlineData(true, "Optional")]
    [InlineData(false, "OtherPlatform")]
    [InlineData(true, "OtherPlatform")]
    public void Non_required_registrations_are_informational(bool compareMetrics, string requirement)
    {
        const string diagnostic = "unreadable optional fixture";
        var face = Inter(FontWeight.Normal);
        var faces = new Dictionary<string, GlyphTypeface?> { ["Inter"] = face };
        var registration = new RegisteredFont("Inter",
            requirement == "Probe" ? FontRole.Probe : FontRole.LatinRuntime,
            requirement == "Optional" ? [] : [requirement == "Probe" ? OSPlatform.Windows : OSPlatform.OSX],
            "optional fixture");
        RegisteredFont[] registrations = [registration];
        string? manifest = null;

        // Even a Probe with RequiredOn populated is informational; an absent optional face is too.
        RegisteredFontTests.AssertPresence(registration, null, OSPlatform.Windows);
        if (compareMetrics)
            RegisteredFontTests.AssertRequiredMetrics(faces, registrations, OSPlatform.Windows, 12,
                (_, _) => throw new InvalidOperationException(diagnostic));
        else
        {
            RegisteredFontTests.WriteManifestAndAssert(faces, registrations, OSPlatform.Windows,
                (_, _) => throw new InvalidOperationException(diagnostic), text => manifest = text);
            Assert.NotNull(manifest);
            Assert.Contains("\tMISMATCH\t" + registration.Role, manifest);
            Assert.Contains(diagnostic, manifest);
        }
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
