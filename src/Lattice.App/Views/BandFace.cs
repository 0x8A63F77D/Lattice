using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Lattice.App.Aggregation;
using Lattice.App.Localization;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using SkiaSharp;

namespace Lattice.App.Views;

/// <summary>UI-thread-only resolution of the fixed metric face, independent of live label text.</summary>
internal static class BandFace
{
    private static readonly Dictionary<(BandLabelRole, Typeface, double, string, string),
        FSharpResult<LabelBand.FaceMetrics, string>> Cache = new();

    // Pure expansion: aliases and embedded font keys are names of legitimate stack members.
    internal static string[] ExpandFamilies(IEnumerable<string> names, IEnumerable<string> defaults) =>
        names.SelectMany(name => name == "$Default" ? defaults : new[] { name })
            .Select(name => name.Contains('#') ? name[(name.LastIndexOf('#') + 1)..] : name)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static FSharpResult<LabelBand.FaceMetrics, string> Resolve(BandLabelRole role, Typeface typeface, double size)
    {
        var key = (role, typeface, size, CultureInfo.CurrentUICulture.Name, CultureInfo.CurrentCulture.Name);
        if (Cache.TryGetValue(key, out var cached)) return cached;
        var result = ResolveUncached(role, typeface, size);
        Cache.Add(key, result);
        return result;
    }

    private static FSharpResult<LabelBand.FaceMetrics, string> ResolveUncached(
        BandLabelRole role, Typeface typeface, double size)
    {
        static FSharpResult<LabelBand.FaceMetrics, string> Error(string message) =>
            FSharpResult<LabelBand.FaceMetrics, string>.NewError(message);

        var labelClass = BandLabelRoles.ToClass(role);
        if (labelClass is null) return Error("BandLabel Role is Undeclared");
        if (!(size > 0) || !double.IsFinite(size)) return Error("Font size must be positive and finite");

        try
        {
            var primary = typeface.GlyphTypeface;
            var allowed = ExpandFamilies(typeface.FontFamily.FamilyNames,
                FontManager.Current.DefaultFontFamily.FamilyNames);
            if (!allowed.Contains(primary.FamilyName, StringComparer.OrdinalIgnoreCase))
                return Error($"Font stack {typeface.FontFamily} substituted by {primary.FamilyName}");

            using var reference = new TextLayout(Strings.TaskStateRunning, typeface, size, Brushes.Black);
            var runs = reference.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>()
                .Select(run => new LabelBand.ShapedRun<GlyphTypeface>(run.ShapedBuffer.GlyphTypeface,
                    CarriesScript(run.Text.Span))).ToArray();
            var face = LabelBand.selectFace(labelClass, primary, ListModule.OfArray(runs));
            var read = FaceMetricsSource.Read(face, size);
            if (read.IsError) return Error(read.ErrorValue);
            var m = read.ResultValue;
            var metrics = LabelBand.metrics(m.Ascent, m.Descent, m.CapHeight);
            return metrics.IsOk ? FSharpResult<LabelBand.FaceMetrics, string>.NewOk(metrics.ResultValue)
                : Error($"Invalid metrics of {m.Family}: {metrics.ErrorValue}");
        }
        catch (InvalidOperationException e) { return Error(e.Message); }
        catch (ArgumentException e) { return Error(e.Message); }
    }

    private static bool CarriesScript(ReadOnlySpan<char> text)
    {
        foreach (var rune in text.EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter)
                return true;
        return false;
    }
}

/// <summary>
/// One <c>SKFontMetrics</c> read, in Skia's own signs (Ascent &lt;= 0, Descent &gt;= 0) and in DIPs at the
/// size it was read at. <see cref="Family"/> is the family name of the Skia typeface that was
/// actually read, so a caller can compare it with the family it asked for and refuse a silent
/// substitution. Feed the three band numbers to <c>LabelBand.metrics</c>, which takes the magnitudes.
/// Gap is included for the diagnostic manifest only; the band geometry excludes it.
/// </summary>
internal readonly record struct SkiaFaceMetrics(string Family, double Ascent, double Descent, double CapHeight,
    double Gap);

/// <summary>
/// The production metrics adapter of the alignment contract (RULING #206; plan section 2.4, F4/F5, D7).
///
/// Reads ascent, descent and cap height from ONE <c>SKFontMetrics</c> of the EXACT <c>SKTypeface</c>
/// behind an Avalonia <see cref="GlyphTypeface"/>. The Skia typeface is reached through
/// <c>GlyphTypeface.PlatformTypeface</c>, which on the Skia backend is the internal
/// <c>Avalonia.Skia.SkiaTypeface</c>; its public <c>SKTypeface</c> property is read by reflection.
/// This is the single place the internal type is touched. Rejected alternatives: the stream route
/// (<c>IPlatformTypeface.TryGetStream</c>) returns the whole file, so a collection member loads as
/// index 0 (F4); a name-based <c>SKTypeface.FromFamilyName</c> substitutes silently.
///
/// Any failure (no Skia backend, an Avalonia upgrade that renamed the type) is an
/// <c>Error</c>, never a guess.
/// </summary>
internal static class FaceMetricsSource
{
    private const string SkiaTypefaceTypeName = "Avalonia.Skia.SkiaTypeface";
    private const string SkTypefacePropertyName = "SKTypeface";

    /// <summary>The exact Skia typeface of <paramref name="face"/>, or an error naming why not.</summary>
    internal static FSharpResult<SKTypeface, string> SkTypefaceOf(GlyphTypeface face)
    {
        var platform = face.PlatformTypeface;
        // The constant type and property let the trimmer retain this exact getter.
        var skiaType = Type.GetType(SkiaTypefaceTypeName + ", Avalonia.Skia");
        if (skiaType is null || platform.GetType() != skiaType)
            return FSharpResult<SKTypeface, string>.NewError(
                $"platform typeface is {platform.GetType().FullName}, not {SkiaTypefaceTypeName} (no Skia backend)");

        var property = skiaType.GetProperty(SkTypefacePropertyName, BindingFlags.Public | BindingFlags.Instance);
        if (property?.GetValue(platform) is not SKTypeface typeface)
            return FSharpResult<SKTypeface, string>.NewError(
                $"{SkiaTypefaceTypeName}.{SkTypefacePropertyName} is missing or null");

        return FSharpResult<SKTypeface, string>.NewOk(typeface);
    }

    /// <summary>
    /// Ascent / descent / cap height of <paramref name="face"/> at <paramref name="size"/> DIPs, from
    /// one <c>SKFont</c> with hinting off (F5: cap height is hinting-sensitive), subpixel and linear
    /// metrics on.
    /// </summary>
    public static FSharpResult<SkiaFaceMetrics, string> Read(GlyphTypeface face, double size)
    {
        if (!(size > 0) || double.IsInfinity(size))
            return FSharpResult<SkiaFaceMetrics, string>.NewError(
                string.Create(CultureInfo.InvariantCulture, $"size {size} is not a positive finite number"));

        var resolved = SkTypefaceOf(face);
        if (resolved.IsError)
            return FSharpResult<SkiaFaceMetrics, string>.NewError(resolved.ErrorValue);

        var typeface = resolved.ResultValue;
        using var font = new SKFont(typeface, (float)size)
        {
            Hinting = SKFontHinting.None,
            Subpixel = true,
            LinearMetrics = true,
        };
        font.GetFontMetrics(out var m);
        return FSharpResult<SkiaFaceMetrics, string>.NewOk(
            new SkiaFaceMetrics(typeface.FamilyName, m.Ascent, m.Descent, m.CapHeight, m.Leading));
    }
}
