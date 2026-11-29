using Avalonia.Media;
using SkiaSharp;

namespace Lattice.VisualTests;

internal readonly record struct OracleFaceMetrics(double Ascent, double Descent, double Gap, double CapHeight);

/// <summary>
/// Public-API-only, independent reader for the alignment gate (plan section 4.1).
/// A stream is a whole font file, so locate the exact collection member before reading metrics.
/// </summary>
internal static class FaceMetricsOracle
{
    /// <summary>The caller owns the returned typeface. No production adapter or reflection is used.</summary>
    internal static SKTypeface OpenTypeface(GlyphTypeface face)
    {
        if (!face.PlatformTypeface.TryGetStream(out var stream))
            throw new InvalidOperationException($"No font stream for {face.FamilyName}.");

        using var copy = new MemoryStream();
        using (stream) stream.CopyTo(copy);
        using var data = SKData.CreateCopy(copy.ToArray());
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
        try
        {
            for (int index = 0; ; index++)
            {
                var candidate = SKTypeface.FromData(data, index);
                if (candidate is null) break;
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

            if (matches != 1)
                throw new InvalidOperationException(
                    $"Expected exactly one stream member for {face.FamilyName} " +
                    $"({face.Weight}, {face.Stretch}, {face.Style}); found {matches}.");

            var result = match!;
            match = null;
            return result;
        }
        finally
        {
            match?.Dispose();
        }
    }

    internal static OracleFaceMetrics Read(GlyphTypeface face, double size)
    {
        using var typeface = OpenTypeface(face);
        using var font = new SKFont(typeface, (float)size)
        {
            Hinting = SKFontHinting.None,
            Subpixel = true,
            LinearMetrics = true,
        };
        font.GetFontMetrics(out var metrics);
        return new(metrics.Ascent, metrics.Descent, metrics.Leading, metrics.CapHeight);
    }
}
