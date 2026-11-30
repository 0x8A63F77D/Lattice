using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Lattice.App.Views;
using Lattice.Tests;
using Xunit;

namespace Lattice.VisualTests;

public class BandLabelTests
{
    private static void Near(double expected, double actual) => Assert.Equal(expected, actual, 0.05);

    [AvaloniaTheory]
    [InlineData(false, "0")]
    [InlineData(false, "0,2,0,3")]
    [InlineData(true, "0")]
    [InlineData(true, "0,2,0,3")]
    [InlineData(false, "0,2.3,0,3.7")]
    [InlineData(true, "0,2.3,0,3.7")]
    public void Content_box_baseline_and_positions_survive_a_mixed_script_swap(bool rounding, string padding)
    {
        var label = new BandLabel
        {
            Role = BandLabelRole.UserData, FontFamily = new FontFamily("fonts:Inter#Inter"),
            FontSize = 12, Text = "HHH", Padding = Thickness.Parse(padding), UseLayoutRounding = rounding,
        };
        var mark = new PathIcon { Width = 12, Height = 12, Data = Geometry.Parse("M0,0 L12,0 12,12 0,12 Z"),
            VerticalAlignment = VerticalAlignment.Center };
        var swatch = new Border { Background = Brushes.Red, VerticalAlignment = VerticalAlignment.Center };
        swatch.Bind(Layoutable.WidthProperty, label.GetObservable(BandLabel.CapHeightProperty));
        swatch.Bind(Layoutable.HeightProperty, label.GetObservable(BandLabel.CapHeightProperty));
        var pair = new StackPanel { Orientation = Orientation.Horizontal, UseLayoutRounding = false,
            VerticalAlignment = VerticalAlignment.Center, Children = { mark, swatch, label } };
        var window = new Window { Width = 500, Height = 100, Content = pair, UseLayoutRounding = false };
        window.Show();
        try
        {
            HeadlessLayout.Layout(window);
            Assert.True(window.TryFindResource("LatticeSmallRadius", out var radius));
            swatch.CornerRadius = Assert.IsType<CornerRadius>(radius);
            Assert.Equal(new CornerRadius(2), swatch.CornerRadius);
            var face = new Typeface(label.FontFamily).GlyphTypeface;
            var m = FaceMetricsOracle.Read(face, 12);
            var p = rounding ? LayoutHelper.RoundLayoutThickness(label.Padding, 1) : label.Padding;
            void Check()
            {
                Near(Math.Abs(m.Ascent) + Math.Abs(m.Descent), label.Bounds.Height - p.Top - p.Bottom);
                Near(p.Top + Math.Abs(m.Ascent), label.DrawnBaselineY);
                Near(m.CapHeight, label.CapHeight);
                Near(m.CapHeight, swatch.Bounds.Width);
                Near(m.CapHeight, swatch.Bounds.Height);
                if (!rounding)
                {
                    Near(label.Bounds.Top + p.Top + Math.Abs(m.Ascent) - m.CapHeight / 2,
                        mark.Bounds.Center.Y);
                    Near(label.Bounds.Top + p.Top + Math.Abs(m.Ascent) - m.CapHeight, swatch.Bounds.Top);
                }
            }
            Check();
            var labelBox = label.Bounds;
            var markBox = mark.Bounds;
            label.Text = "HHH运行中";
            HeadlessLayout.Layout(window);
            Check();
            Near(labelBox.Top, label.Bounds.Top);
            Near(labelBox.Height, label.Bounds.Height);
            Assert.Equal(markBox, mark.Bounds);
            var fallback = label.TextLayout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>()
                .Select(run => run.ShapedBuffer.GlyphTypeface)
                .FirstOrDefault(f => HanCoverage.MissingReferenceIdeographs(f.CharacterToGlyphMap.GetGlyph).Length == 0);
            Assert.NotNull(fallback); // A missing Han fallback must not manufacture a green swap.
        }
        finally { window.Close(); }
    }

    private static string CjkFamily => OperatingSystem.IsWindows() ? "Microsoft YaHei"
        : OperatingSystem.IsMacOS() ? "PingFang SC" : "Noto Sans CJK SC";

    [AvaloniaFact]
    public void Cjk_primary_and_nonzero_gap_probe_have_exact_content_geometry()
    {
        foreach (var family in new[] { CjkFamily, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? "Arial" : "Liberation Sans" })
        {
            var label = new BandLabel { Role = BandLabelRole.UserData, FontFamily = new FontFamily(family),
                FontSize = 12, Text = "HHH", Padding = new Thickness(0, 2, 0, 3), UseLayoutRounding = false };
            var mark = new Border { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
            var window = new Window { Width = 350, Height = 100, Content = new StackPanel
                { UseLayoutRounding = false, Orientation = Orientation.Horizontal, Children = { mark, label } } };
            window.Show();
            try
            {
                HeadlessLayout.Layout(window);
                Assert.Null(label.MetricsError);
                var face = new Typeface(label.FontFamily).GlyphTypeface;
                Assert.Equal(family, face.FamilyName);
                var m = FaceMetricsOracle.Read(face, 12);
                Near(Math.Abs(m.Ascent) + Math.Abs(m.Descent), label.Bounds.Height - 5);
                Near(2 + Math.Abs(m.Ascent), label.DrawnBaselineY);
                Near(label.Bounds.Top + 2 + Math.Abs(m.Ascent) - m.CapHeight / 2, mark.Bounds.Center.Y);
                if (family == CjkFamily) HanCoverage.RequireReferenceCoverage("S2 CJK primary", face);
                else Assert.True(m.Gap > 0, "The nonzero gap fixture must exercise real line leading");
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTheory]
    [InlineData("en-US", false)]
    [InlineData("zh-CN", false)]
    [InlineData("ja-JP", false)]
    [InlineData("zh-CN", true)]
    public void Fixed_reference_selects_the_expected_face_independent_of_live_text(string culture, bool userData)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            var family = new FontFamily($"fonts:Inter#Inter, {CjkFamily}");
            var label = new BandLabel { Role = userData ? BandLabelRole.UserData : BandLabelRole.Localized,
                FontFamily = family, FontSize = 12, Text = "HHH", UseLayoutRounding = false };
            var window = new Window { Width = 350, Height = 100, Content = new StackPanel
                { UseLayoutRounding = false, Children = { label } } };
            window.Show();
            try
            {
                HeadlessLayout.Layout(window);
                var expected = culture == "zh-CN" && !userData ? new FontFamily(CjkFamily) : new FontFamily("fonts:Inter#Inter");
                var face = new Typeface(expected).GlyphTypeface;
                if (culture == "zh-CN") HanCoverage.RequireReferenceCoverage("S2 explicit CJK stack", new Typeface(new FontFamily(CjkFamily)).GlyphTypeface);
                Assert.Null(label.MetricsError);
                var metrics = FaceMetricsOracle.Read(face, 12);
                Near(Math.Abs(metrics.Ascent) + Math.Abs(metrics.Descent), label.Bounds.Height);
                Near(Math.Abs(metrics.Ascent), label.DrawnBaselineY);
                Near(metrics.CapHeight, label.CapHeight);
                var top = label.Bounds.Top;
                label.Text = "运行中HHH";
                HeadlessLayout.Layout(window);
                Near(top, label.Bounds.Top);
                Near(Math.Abs(metrics.Ascent), label.DrawnBaselineY);
            }
            finally { window.Close(); }
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    [AvaloniaFact]
    public void Inherited_default_family_resolves_and_tracks_inherited_font_changes()
    {
        var label = new BandLabel { Role = BandLabelRole.UserData, Text = "Running", UseLayoutRounding = false };
        var window = new Window { Width = 400, Height = 100, FontFamily = FontFamily.Default, Content = new StackPanel
            { UseLayoutRounding = false, Children = { label } } };
        window.Show();
        try
        {
            HeadlessLayout.Layout(window);
            Assert.Equal(FontFamily.Default, label.FontFamily);
            foreach (var size in new[] { 11d, 13d })
            {
                window.FontSize = size;
                window.FontWeight = FontWeight.Bold;
                HeadlessLayout.Layout(window);
                Assert.Null(label.MetricsError);
                var m = FaceMetricsOracle.Read(new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch).GlyphTypeface, size);
                Near(Math.Abs(m.Ascent) + Math.Abs(m.Descent), label.Bounds.Height);
                Near(Math.Abs(m.Ascent), label.DrawnBaselineY);
                Near(m.CapHeight, label.CapHeight);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Substitution_is_refused_and_undeclared_layout_is_plain()
    {
        var missing = BandFace.Resolve(BandLabelRole.UserData, new Typeface(new FontFamily("Lattice Missing 7f3a")), 12);
        Assert.True(missing.IsError);
        Assert.Contains("substituted", missing.ErrorValue);
        var label = new BandLabel { Text = "Running", FontSize = 12 };
        var plain = new TextBlock { Text = label.Text, FontSize = 12 };
        var window = new Window { Width = 300, Height = 100, Content = new StackPanel
            { UseLayoutRounding = false, Children = { label, plain } } };
        window.Show();
        try
        {
            HeadlessLayout.Layout(window);
            Assert.Contains("Undeclared", label.MetricsError);
            Near(plain.Bounds.Height, label.Bounds.Height);
            Assert.Equal(12, label.CapHeight);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void TextBlock_selectors_and_single_line_contract_survive_subclassing()
    {
        var label = new BandLabel { Role = BandLabelRole.UserData, Text = "Running repeatedly for a very long time\nsecond line",
            FontSize = 12, Width = 35, UseLayoutRounding = false };
        label.Classes.Add("numeric");
        label.Classes.Add("probe");
        var window = new Window { Width = 300, Height = 100, Content = new StackPanel
            { UseLayoutRounding = false, Children = { label } } };
        window.Styles.Add(new Style(selector => selector.OfType<TextBlock>().Class("probe"))
            { Setters = { new Setter(TextBlock.ForegroundProperty, Brushes.Red) } });
        window.Show();
        try
        {
            HeadlessLayout.Layout(window);
            Assert.Equal(Brushes.Red, label.Foreground);
            Assert.Equal(FontFeature.Parse("+tnum"), Assert.Single(label.FontFeatures!));
            Assert.Single(label.TextLayout.TextLines);
            var m = FaceMetricsOracle.Read(new Typeface(label.FontFamily).GlyphTypeface, 12);
            Near(Math.Abs(m.Ascent) + Math.Abs(m.Descent), label.Bounds.Height);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Local_margin_defeats_the_band_and_is_observable_by_the_gate()
    {
        var label = new BandLabel { Role = BandLabelRole.UserData, Text = "HHH", FontSize = 12, FontFamily = new FontFamily("fonts:Inter#Inter"),
            Margin = new Thickness(0), Padding = new Thickness(0, 2, 0, 3), UseLayoutRounding = false };
        var mark = new Border { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        var window = new Window { Width = 300, Height = 100, Content = new StackPanel
            { Orientation = Orientation.Horizontal, UseLayoutRounding = false, Children = { mark, label } } };
        window.Show();
        try
        {
            HeadlessLayout.Layout(window);
            var m = FaceMetricsOracle.Read(new Typeface(label.FontFamily).GlyphTypeface, 12);
            double Error() => Math.Abs(mark.Bounds.Center.Y - (label.Bounds.Top + label.Padding.Top + Math.Abs(m.Ascent) - m.CapHeight / 2));
            Assert.True(Error() > 0.05);
            label.ClearValue(Layoutable.MarginProperty);
            HeadlessLayout.Layout(window);
            Assert.True(Error() <= 0.05);
        }
        finally { window.Close(); }
    }

    // Compare real pixels with an independent drawing origin. DrawnBaselineY alone cannot catch
    // a removed RenderTextLayout override: the diagnostic could still report the intended value.
    [AvaloniaTheory]
    [InlineData("HHH")]
    [InlineData("HHH运行中")]
    public void Painted_text_uses_the_oracle_baseline_even_when_fallback_raises_the_line(string text)
    {
        var family = new FontFamily($"fonts:Inter#Inter, {CjkFamily}");
        var label = new BandLabel { Role = BandLabelRole.UserData, FontFamily = family, FontSize = 12,
            Text = text, Margin = new Thickness(0), Padding = new Thickness(0, 2, 0, 3),
            Foreground = Brushes.Red, UseLayoutRounding = false };
        var canvas = new Canvas { UseLayoutRounding = false, Children = { label } };
        Canvas.SetLeft(label, 10);
        Canvas.SetTop(label, 20);
        var window = new Window { Width = 450, Height = 100, Background = Brushes.White, Content = canvas,
            UseLayoutRounding = false };
        window.Show();
        try
        {
            HeadlessLayout.Layout(window);
            var m = FaceMetricsOracle.Read(new Typeface(new FontFamily("fonts:Inter#Inter")).GlyphTypeface, 12);
            var reference = new OracleText(label.TextLayout, label.Padding.Top + Math.Abs(m.Ascent))
                { Width = label.Bounds.Width, Height = label.Bounds.Height, ClipToBounds = true, UseLayoutRounding = false };
            canvas.Children.Add(reference);
            Canvas.SetLeft(reference, 210);
            Canvas.SetTop(reference, label.Bounds.Top);
            HeadlessLayout.Layout(window);
            using var warm = window.CaptureRenderedFrame();
            HeadlessLayout.Layout(window);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var pixels = PixelBuffer.From(frame);
            int painted = 0;
            for (int y = 18; y < 45; y++)
                for (int x = 0; x < (int)Math.Ceiling(label.Bounds.Width); x++)
                {
                    var actual = pixels.Rgb(10 + x, y);
                    Assert.Equal(pixels.Rgb(210 + x, y), actual);
                    if (actual.r > actual.g + 20) painted++;
                }
            Assert.True(painted > 10, "Chromatic glyph coverage must be present");
        }
        finally { window.Close(); }
    }

    private sealed class OracleText(TextLayout layout, double baseline) : Control
    {
        public override void Render(DrawingContext context) =>
            layout.Draw(context, new Point(0, baseline - layout.TextLines[0].Baseline));
    }
}
