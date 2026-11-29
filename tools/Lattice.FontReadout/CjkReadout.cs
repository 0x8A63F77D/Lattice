using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using Lattice.Tests;

namespace Lattice.FontReadout;

internal sealed record CjkFallbackRow(string Primary, string Culture, string ResolvedFamily,
    string[] MissingIdeographs);

internal static class CjkReadout
{
    internal static CjkFallbackRow[] Read(FontFamily primary, CultureInfo culture)
    {
        // Each (primary, culture) probe owns a process: Avalonia's loaded-family cache
        // can otherwise return an earlier culture's Han face before asking the platform.
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(typeof(CjkReadout).Assembly.Location);
        start.ArgumentList.Add("--cjk-probe");
        start.ArgumentList.Add(primary.ToString());
        start.ArgumentList.Add(culture.Name);
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Cannot start the isolated CJK font probe.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        string json = output.GetAwaiter().GetResult();
        string diagnostic = error.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"CJK font probe exited {process.ExitCode}: {diagnostic}");
        return JsonSerializer.Deserialize<CjkFallbackRow[]>(json)
            ?? throw new InvalidOperationException("CJK font probe returned no rows.");
    }

    // Only the one-probe worker uses this path; never reuse its font manager for another culture.
    internal static CjkFallbackRow[] ReadInProcess(FontFamily primary, CultureInfo culture)
    {
        var typeface = new Typeface(primary);
        var properties = new GenericTextRunProperties(typeface, 12, cultureInfo: culture);
        using var layout = new TextLayout(HanCoverage.ReferenceText, typeface, 12, Brushes.Black,
            textStyleOverrides:
            [new ValueSpan<TextRunProperties>(0, HanCoverage.ReferenceText.Length, properties)]);
        // Materialize while the layout owns its shaped runs; the manifest keeps only values.
        var faces = layout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>()
            .Select(run => run.ShapedBuffer.GlyphTypeface).DistinctBy(face => face.FamilyName).ToArray();
        if (faces.Length == 0)
            return [new(primary.Name, culture.Name, "ABSENT", ["运", "行", "中"])];
        return faces.Select(face => new CjkFallbackRow(primary.Name, culture.Name, face.FamilyName,
            HanCoverage.MissingReferenceIdeographs(face.CharacterToGlyphMap.GetGlyph))).ToArray();
    }

    internal static string Manifest(IEnumerable<CjkFallbackRow> rows)
    {
        const string header = "primary\tculture\treference\tresolvedFamily\tcoversReference\tmissingIdeographs";
        return string.Join(Environment.NewLine, new[] { header }.Concat(rows.Select(row =>
            $"{row.Primary}\t{row.Culture}\t{HanCoverage.ReferenceText}\t{row.ResolvedFamily}\t" +
            $"{(row.MissingIdeographs.Length == 0 ? "YES" : "NO")}\t" +
            (row.MissingIdeographs.Length == 0 ? "-" : string.Concat(row.MissingIdeographs)))))
            + Environment.NewLine;
    }
}
