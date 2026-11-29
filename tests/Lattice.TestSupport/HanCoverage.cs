using Avalonia.Media;

namespace Lattice.Tests;

/// <summary>Plan section 4.6: call before every zh / zh-en gate row, on its expected Localized face.</summary>
public static class HanCoverage
{
    public const string ReferenceText = "运行中";

    public static string[] MissingReferenceIdeographs(Func<int, ushort> glyphForCodepoint) =>
        ReferenceText.EnumerateRunes().Where(rune => glyphForCodepoint(rune.Value) == 0)
            .Select(rune => rune.ToString()).ToArray();

    public static void RequireReferenceCoverage(string leg, string family, Func<int, ushort> glyphForCodepoint)
    {
        string[] missing = MissingReferenceIdeographs(glyphForCodepoint);
        if (missing.Length != 0)
            throw new InvalidOperationException(
                $"Han coverage precondition failed on {leg}: expected Localized face {family} " +
                $"lacks {string.Concat(missing)} from {ReferenceText}.");
    }

    public static void RequireReferenceCoverage(string leg, GlyphTypeface face) =>
        RequireReferenceCoverage(leg, face.FamilyName, face.CharacterToGlyphMap.GetGlyph);
}
