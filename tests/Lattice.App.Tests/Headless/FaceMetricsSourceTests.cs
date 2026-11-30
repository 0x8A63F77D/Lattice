using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Lattice.App.Views;
using Xunit;

namespace Lattice.App.Tests.Headless;

/// <summary>This assembly runs the fake drawing backend: there is no Skia typeface to read, and the
/// adapter must say so with an Error instead of guessing (plan section 2.4).</summary>
public class FaceMetricsSourceTests
{
    [AvaloniaFact]
    public void Without_a_skia_backend_Read_is_an_error()
    {
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(FontFamily.Default), out var face));
        var r = FaceMetricsSource.Read(face, 12);
        Assert.True(r.IsError);
        Assert.Contains("no Skia backend", r.ErrorValue);
    }
}
