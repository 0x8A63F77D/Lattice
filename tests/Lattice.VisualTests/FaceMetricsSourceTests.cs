using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Lattice.App.Views;
using SkiaSharp;
using Xunit;

namespace Lattice.VisualTests;

/// <summary>
/// Unit gate for <see cref="FaceMetricsSource"/> (plan S1.1; F4/F5). The reference reader in this
/// file uses PUBLIC SkiaSharp API only (stream copied into SKData, scanned by collection index).
/// It is a stand-in for the independent FaceMetricsOracle of S1.2, which supersedes it.
/// </summary>
public class FaceMetricsSourceTests
{
    private const double Tolerance = 1e-6;

    /// <summary>Faces that are members of a font collection (F4) when the host has them.</summary>
    private static readonly string[] CollectionFamilies =
        ["Microsoft YaHei", "Microsoft YaHei UI", "PingFang SC", "WenQuanYi Zen Hei Mono"];

    private static readonly string[] HintingSensitiveFamilies = ["DejaVu Sans"];

    private static GlyphTypeface? Present(string family)
    {
        if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily(family)), out var face))
            return null;
        return face.FamilyName == family ? face : null; // a substituted family is ABSENT
    }

    /// <summary>Reference read: public API only. Finds the collection member whose family and style
    /// match the glyph typeface; fails loudly unless exactly one does.</summary>
    private static SKFontMetrics Reference(GlyphTypeface face, double size, bool hinted = false)
    {
        Assert.True(face.PlatformTypeface.TryGetStream(out var stream));
        using var copy = new MemoryStream();
        using (stream) stream.CopyTo(copy);
        using var data = SKData.CreateCopy(copy.ToArray());

        var matches = new List<SKTypeface>();
        for (int i = 0; i < 64; i++)
        {
            var candidate = SKTypeface.FromData(data, i);
            if (candidate is null) break;
            if (candidate.FamilyName == face.FamilyName
                && candidate.FontWeight == (int)face.Weight
                && candidate.FontSlant == (face.Style == FontStyle.Normal ? SKFontStyleSlant.Upright
                    : face.Style == FontStyle.Italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Oblique))
                matches.Add(candidate);
            else candidate.Dispose();
        }
        var typeface = Assert.Single(matches);
        using var font = hinted
            ? new SKFont(typeface, (float)size)
            : new SKFont(typeface, (float)size) { Hinting = SKFontHinting.None, Subpixel = true, LinearMetrics = true };
        font.GetFontMetrics(out var m);
        return m;
    }

    private static SkiaFaceMetrics Read(GlyphTypeface face, double size)
    {
        var r = FaceMetricsSource.Read(face, size);
        Assert.True(r.IsOk, r.IsError ? r.ErrorValue : "");
        return r.ResultValue;
    }

    [AvaloniaTheory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public void Reads_Inter_equal_to_the_public_api_reference(double size)
    {
        var face = Present("Inter");
        Assert.NotNull(face);
        var got = Read(face!, size);
        var want = Reference(face!, size);
        Assert.Equal(want.Ascent, got.Ascent, Tolerance);
        Assert.Equal(want.Descent, got.Descent, Tolerance);
        Assert.Equal(want.CapHeight, got.CapHeight, Tolerance);
        Assert.True(got.Ascent < 0 && got.Descent > 0 && got.CapHeight > 0, "Skia signs are preserved");
        Assert.Equal("Inter", got.Family);
    }

    [AvaloniaFact]
    public void Reads_the_exact_collection_member_not_index_zero()
    {
        // F4: the stream route loads index 0 of a collection. Present only where the host ships a
        // collection face; every leg of the CI matrix registers at least one (plan section 4.1).
        var present = CollectionFamilies.Select(f => (f, face: Present(f))).Where(t => t.face is not null).ToList();
        foreach (var (family, face) in present)
        {
            var got = Read(face!, 12);
            var want = Reference(face!, 12);
            Assert.Equal(family, got.Family);
            Assert.Equal(want.CapHeight, got.CapHeight, Tolerance);
            Assert.Equal(want.Ascent, got.Ascent, Tolerance);
            Assert.Equal(want.Descent, got.Descent, Tolerance);
        }
    }

    [AvaloniaFact]
    public void Read_is_unhinted_where_hinting_moves_cap_height()
    {
        // F5: DejaVu Sans 12 px cap 9.000 hinted vs 8.750 unhinted.
        var face = Present(HintingSensitiveFamilies[0]);
        if (face is null) return; // not on this host; Inter is hinting-insensitive, see report
        var got = Read(face, 12);
        var hinted = Reference(face, 12, hinted: true);
        var unhinted = Reference(face, 12);
        Assert.NotEqual(hinted.CapHeight, unhinted.CapHeight);
        Assert.Equal(unhinted.CapHeight, got.CapHeight, Tolerance);
    }

    [AvaloniaFact]
    public void A_substituted_family_is_visible_in_the_result()
    {
        // The font manager answers an unknown family with the default face. The adapter must read
        // THAT face and say so, so a caller comparing Family with the request refuses it.
        const string missing = "Lattice Nonexistent Family 7f3a";
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily(missing)), out var face));
        Assert.Null(Present(missing));
        var got = Read(face, 12);
        Assert.NotEqual(missing, got.Family);
        Assert.Equal(face.FamilyName, got.Family);
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Rejects_a_non_positive_or_non_finite_size(double size)
    {
        var face = Present("Inter");
        Assert.NotNull(face);
        Assert.True(FaceMetricsSource.Read(face!, size).IsError);
    }
}
