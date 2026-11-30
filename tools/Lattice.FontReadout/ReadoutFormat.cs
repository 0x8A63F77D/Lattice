using System.Globalization;

namespace Lattice.FontReadout;

internal readonly record struct MetricsRow(string Family, double Size, double Ascent, double Descent,
    double Gap, double CapHeight);

internal static class ReadoutFormat
{
    internal static string? ParseExpected(string[] args)
    {
        if (args.Length == 0) return null;
        if (args.Length == 2 && args[0] == "--expect" && !string.IsNullOrWhiteSpace(args[1]))
            return args[1];
        throw new ArgumentException("Usage: Lattice.FontReadout [--expect <family>]");
    }

    internal static string? CheckExpected(string resolved, string? expected, bool isMacOS)
    {
        if (isMacOS && resolved != "Helvetica")
            return $"macOS unpinned default must resolve to Helvetica; resolved {resolved}.";
        if (expected is not null && resolved != expected)
            return $"Expected default {expected}; resolved {resolved}.";
        return null;
    }

    internal static string Manifest(string defaultFamily, string resolved, string skiaDefault,
        IEnumerable<MetricsRow> rows)
    {
        string[] metadata =
        [
            $"defaultFontFamily\t{defaultFamily}", $"resolvedFamily\t{resolved}",
            $"skiaDefaultFamily\t{skiaDefault}", "family\tsize\tA\tD\tgap\tC",
        ];
        return string.Join(Environment.NewLine, metadata.Concat(rows.Select(row =>
            string.Create(CultureInfo.InvariantCulture,
                $"{row.Family}\t{row.Size:R}\t{Math.Abs(row.Ascent):R}\t{Math.Abs(row.Descent):R}\t{row.Gap:R}\t{row.CapHeight:R}"))))
            + Environment.NewLine;
    }
}
