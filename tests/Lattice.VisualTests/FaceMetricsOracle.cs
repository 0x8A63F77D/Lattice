using Avalonia.Media;
using SkiaSharp;

namespace Lattice.VisualTests;

internal readonly record struct OracleFaceMetrics(double Ascent, double Descent, double Gap, double CapHeight,
    string Source = "stream");

/// <summary>
/// Public-API-only, independent reader for the alignment gate (plan section 4.1).
/// A stream is a whole font file, so locate the exact collection member before reading metrics.
/// If Skia cannot load any member, resolve the same exact face through its public font manager.
/// </summary>
internal static class FaceMetricsOracle
{
    /// <summary>The caller owns the returned typeface. No production adapter or reflection is used.</summary>
    internal static SKTypeface OpenTypeface(GlyphTypeface face) => OpenTypeface(face, out _);

    private static SKTypeface OpenTypeface(GlyphTypeface face, out string source)
    {
        if (!face.PlatformTypeface.TryGetStream(out var stream))
            throw new InvalidOperationException($"No font stream for {face.FamilyName}.");

        using var copy = new MemoryStream();
        using (stream) stream.CopyTo(copy);
        using var data = SKData.CreateCopy(copy.ToArray());
        return OpenTypeface(face, data, () => FontManager.Current.SystemFonts.Select(family => family.Name), out source);
    }

    // Stream, system-name and resolver seams exercise OS-specific failure paths on every CI host.
    internal static SKTypeface OpenTypeface(GlyphTypeface face, SKData data,
        Func<IEnumerable<string>> systemFamilies, out string source,
        Func<string, SKFontStyle, SKTypeface?>? resolveSystemFace = null)
    {
        source = "stream";
#pragma warning disable CS8524 // All named styles are covered; unnamed enum values must fail.
        var slant = face.Style switch
        {
            FontStyle.Normal => SKFontStyleSlant.Upright,
            FontStyle.Italic => SKFontStyleSlant.Italic,
            FontStyle.Oblique => SKFontStyleSlant.Oblique,
        };
#pragma warning restore CS8524

        SKTypeface? match = null;
        int matches = 0;
        var members = new List<string>();
        try
        {
            for (int index = 0; ; index++)
            {
                var candidate = SKTypeface.FromData(data, index);
                if (candidate is null) break;
                members.Add($"stream[{index}]: family={candidate.FamilyName}; weight={candidate.FontWeight}; " +
                    $"width={candidate.FontWidth}; slant={candidate.FontSlant}");
                if (candidate.FamilyName == face.FamilyName
                    && candidate.FontWeight == (int)face.Weight
                    && candidate.FontWidth == (int)face.Stretch
                    && candidate.FontSlant == slant)
                {
                    matches++;
                    if (match is null) match = candidate;
                    else candidate.Dispose();
                }
                else candidate.Dispose();
            }

            // Some macOS system streams cannot be reopened by Skia. Do not use this fallback
            // for a loadable stream with an inexact or ambiguous member: that remains a failure.
            if (members.Count == 0)
            {
                using var style = new SKFontStyle((int)face.Weight, (int)face.Stretch, slant);
                var candidate = (resolveSystemFace ?? ResolveSystemFace)(face.FamilyName, style);
                if (candidate is not null)
                {
                    members.Add($"SKFontManager: family={candidate.FamilyName}; weight={candidate.FontWeight}; " +
                        $"width={candidate.FontWidth}; slant={candidate.FontSlant}");
                    if (candidate.FamilyName == face.FamilyName
                        && candidate.FontWeight == (int)face.Weight
                        && candidate.FontWidth == (int)face.Stretch
                        && candidate.FontSlant == slant)
                    {
                        source = "SKFontManager";
                        return candidate;
                    }
                    candidate.Dispose();
                }
                else members.Add("SKFontManager: no face");
            }

            if (matches != 1)
                throw new InvalidOperationException(
                    $"Expected exactly one stream member for {face.FamilyName} " +
                    $"({face.Weight}, {face.Stretch}, {face.Style}); found {matches}. " +
                    $"Candidates: {string.Join(" | ", members)}; " +
                    DescribeSystemFamilies(face.FamilyName, systemFamilies()));

            var result = match!;
            match = null;
            return result;
        }
        finally
        {
            match?.Dispose();
        }
    }

    private static SKTypeface? ResolveSystemFace(string family, SKFontStyle style) =>
        SKFontManager.Default.MatchFamily(family, style);

    internal static string DescribeSystemFamilies(string family) =>
        DescribeSystemFamilies(family, FontManager.Current.SystemFonts.Select(font => font.Name));

    internal static string DescribeSystemFamilies(string family, IEnumerable<string> systemFamilies)
    {
        string token = family.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
        var related = systemFamilies.Where(name => name.Contains(token, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase);
        return $"system families containing '{token}': [{string.Join(", ", related)}]";
    }

    internal static OracleFaceMetrics Read(GlyphTypeface face, double size)
    {
        using var typeface = OpenTypeface(face, out var source);
        using var font = new SKFont(typeface, (float)size)
        {
            Hinting = SKFontHinting.None,
            Subpixel = true,
            LinearMetrics = true,
        };
        font.GetFontMetrics(out var metrics);
        return new(metrics.Ascent, metrics.Descent, metrics.Leading, metrics.CapHeight, source);
    }
}
