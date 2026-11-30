using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Lattice.App.Views;
using SkiaSharp;

namespace Lattice.FontReadout;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool cjkProbe = args is ["--cjk-probe", _, _];
        string? expected;
        try { expected = cjkProbe ? null : ReadoutFormat.ParseExpected(args); }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }

        // Production font configuration, without a windowing platform or the visual host's pin.
        AppBuilder.Configure<Lattice.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();

        if (cjkProbe)
        {
            Console.Write(JsonSerializer.Serialize(CjkReadout.ReadInProcess(
                new FontFamily(args[1]), CultureInfo.GetCultureInfo(args[2]))));
            return 0;
        }

        var family = FontManager.Current.DefaultFontFamily;
        if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(family), out var face))
            throw new InvalidOperationException($"Cannot resolve default font {family}.");

        var rows = new[] { 11, 12, 13 }.Select(size =>
        {
            var result = FaceMetricsSource.Read(face, size);
            if (result.IsError) throw new InvalidOperationException(result.ErrorValue);
            var metrics = result.ResultValue;
            return new MetricsRow(metrics.Family, size, metrics.Ascent, metrics.Descent,
                metrics.Gap, metrics.CapHeight);
        }).ToArray();
        string manifest = ReadoutFormat.Manifest(family.ToString(), face.FamilyName,
            SKTypeface.Default.FamilyName, rows);
        Console.Write(manifest);

        // Explicit embedded Inter is a probe stack only; the runtime default stays unpinned.
        var inter = new FontFamily("avares://Avalonia.Fonts.Inter/Assets#Inter");
        if (new Typeface(inter).GlyphTypeface.FamilyName != "Inter")
            throw new InvalidOperationException("The explicit Inter probe stack did not resolve to Inter.");
        var cjkRows = new[] { inter, family }.SelectMany(primary =>
            new[] { "en-US", "zh-CN" }.SelectMany(culture =>
                CjkReadout.Read(primary, CultureInfo.GetCultureInfo(culture)))).ToArray();
        string cjkManifest = CjkReadout.Manifest(cjkRows);
        Console.Write(cjkManifest);
        string? directory = Environment.GetEnvironmentVariable("LATTICE_FONT_MANIFEST_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
            string os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
            File.WriteAllText(Path.Combine(directory, $"{os}.default.tsv"), manifest);
            File.WriteAllText(Path.Combine(directory, $"{os}.cjk.tsv"), cjkManifest);
        }

        string? errorMessage = ReadoutFormat.CheckExpected(face.FamilyName, expected, OperatingSystem.IsMacOS());
        if (errorMessage is null) return 0;
        Console.Error.WriteLine(errorMessage);
        return 1;
    }
}
