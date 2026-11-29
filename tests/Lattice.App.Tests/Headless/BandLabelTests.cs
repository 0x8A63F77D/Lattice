using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Lattice.App.Views;
using Lattice.Tests;
using Xunit;

namespace Lattice.App.Tests.Headless;

public class BandLabelTests
{
    [AvaloniaFact]
    public void No_skia_backend_degrades_to_plain_text_geometry()
    {
        var label = new BandLabel { Role = BandLabelRole.UserData, Text = "Running", FontFamily = new FontFamily("BareMinimum"),
            Padding = new Thickness(0, 2, 0, 3) };
        var plain = new TextBlock { Text = label.Text, Padding = label.Padding, FontFamily = label.FontFamily };
        var window = new Window { Width = 300, Height = 100, FontFamily = FontFamily.Default,
            Content = new StackPanel { Children = { label, plain }, UseLayoutRounding = false } };
        window.Show();
        try
        {
            HeadlessLayout.Layout(window);
            Assert.Contains("no Skia backend", label.MetricsError);
            Assert.Equal(plain.Bounds.Height, label.Bounds.Height);
            Assert.Equal(12, label.CapHeight);
            Assert.Equal(default, label.SlotMargin);
        }
        finally { window.Close(); }
    }
}
