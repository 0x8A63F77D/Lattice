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
        string? expected;
        try { expected = ReadoutFormat.ParseExpected(args); }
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
        string? directory = Environment.GetEnvironmentVariable("LATTICE_FONT_MANIFEST_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
            string os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
            File.WriteAllText(Path.Combine(directory, $"{os}.default.tsv"), manifest);
        }

        string? errorMessage = ReadoutFormat.CheckExpected(face.FamilyName, expected, OperatingSystem.IsMacOS());
        if (errorMessage is null) return 0;
        Console.Error.WriteLine(errorMessage);
        return 1;
    }
}
