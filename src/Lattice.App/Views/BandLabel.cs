using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Lattice.App.Aggregation;

namespace Lattice.App.Views;

/// <summary>Explicit label classification; Undeclared degrades to plain layout and fails the site gate.</summary>
public enum BandLabelRole { Undeclared, Localized, UserData }

internal static class BandLabelRoles
{
#pragma warning disable CS8524 // Keep CS8509's new-named-case guard; unnamed enum values must fail.
    public static LabelBand.LabelClass? ToClass(BandLabelRole role) => role switch
    {
        BandLabelRole.Undeclared => null,
        BandLabelRole.Localized => LabelBand.LabelClass.Localized,
        BandLabelRole.UserData => LabelBand.LabelClass.UserData,
    };
#pragma warning restore CS8524
}

/// <summary>Single-line, plain-text label with a fixed content box and top-anchored baseline.
/// Its layout slot is the cap band. Pair panels must disable layout rounding.</summary>
public sealed class BandLabel : TextBlock
{
    public static readonly StyledProperty<BandLabelRole> RoleProperty =
        AvaloniaProperty.Register<BandLabel, BandLabelRole>(nameof(Role));
    public static readonly DirectProperty<BandLabel, double> CapHeightProperty =
        AvaloniaProperty.RegisterDirect<BandLabel, double>(nameof(CapHeight), label => label.CapHeight);
    public static readonly DirectProperty<BandLabel, Thickness> SlotMarginProperty =
        AvaloniaProperty.RegisterDirect<BandLabel, Thickness>(nameof(SlotMargin), label => label.SlotMargin);

    private LabelBand.Geometry? _geometry;
    private double _capHeight = 12;
    private Thickness _slotMargin;

    public BandLabelRole Role { get => GetValue(RoleProperty); set => SetValue(RoleProperty, value); }
    public double CapHeight => _capHeight;
    public Thickness SlotMargin => _slotMargin;
    internal string? MetricsError { get; private set; }
    protected override Type StyleKeyOverride => typeof(TextBlock);

    public BandLabel() => Classes.Add("bandLabel");

    private Thickness EffectivePadding => UseLayoutRounding
        ? LayoutHelper.RoundLayoutThickness(Padding, LayoutHelper.GetLayoutScale(this)) : Padding;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ResolveGeometry();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RoleProperty || change.Property == FontFamilyProperty
            || change.Property == FontSizeProperty || change.Property == FontWeightProperty
            || change.Property == FontStyleProperty || change.Property == FontStretchProperty)
            ResolveGeometry();
        else if (change.Property == PaddingProperty || change.Property == UseLayoutRoundingProperty)
        {
            UpdateSlot();
            InvalidateMeasure();
        }
    }

    private void ResolveGeometry()
    {
        var result = BandFace.Resolve(Role, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize);
        _geometry = result.IsOk ? LabelBand.geometry(result.ResultValue) : null;
        MetricsError = result.IsError ? result.ErrorValue : null;
        SetAndRaise(CapHeightProperty, ref _capHeight, result.IsOk ? result.ResultValue.CapHeight : 12);
        UpdateSlot();
        InvalidateMeasure();
    }

    private void UpdateSlot()
    {
        var margin = default(Thickness);
        if (_geometry is { } g)
        {
            var insets = LabelBand.slotInsets(g);
            var padding = EffectivePadding;
            // Collapse the outer box, including padding, onto the content's cap band.
            margin = new Thickness(0, -padding.Top - insets.Item1, 0, -padding.Bottom - insets.Item2);
        }
        SetAndRaise(SlotMarginProperty, ref _slotMargin, margin);
        SetValue(MarginProperty, margin, BindingPriority.Style);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var natural = base.MeasureOverride(availableSize);
        var padding = EffectivePadding;
        return _geometry is { } g ? natural.WithHeight(g.BoxHeight + padding.Top + padding.Bottom) : natural;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // Layoutable rounds the requested size up before calling us. Keep the content box exact
        // even in the padding-rounding tests; the pair still owes UseLayoutRounding=False.
        var padding = EffectivePadding;
        return base.ArrangeOverride(_geometry is { } g
            ? finalSize.WithHeight(g.BoxHeight + padding.Top + padding.Bottom) : finalSize);
    }

    private double DrawOriginY(double layoutBaseline) =>
        _geometry is { } g ? EffectivePadding.Top + LabelBand.drawOrigin(g, layoutBaseline) : EffectivePadding.Top;

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        if (_geometry is not null && TextLayout.TextLines is [var first, ..])
            origin = origin.WithY(DrawOriginY(first.Baseline));
        base.RenderTextLayout(context, origin);
    }

    internal double DrawnBaselineY => TextLayout.TextLines is [var first, ..]
        ? DrawOriginY(first.Baseline) + first.Baseline : double.NaN;
}
