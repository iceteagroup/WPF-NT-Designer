// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

// The vendor's XAML namespace (Phase 16r): the designer writes a dropped gauge as <vg:Gauge> with this URI declared,
// unless the document already maps the CLR namespace (GaugeView.xaml's clr-namespace v).
[assembly: XmlnsDefinition("urn:vendor:gauge", "Vendor")]
[assembly: XmlnsPrefix("urn:vendor:gauge", "vg")]

namespace Vendor;

/// <summary>A horizontal bar gauge: a grey track filled in green up to <see cref="Value"/> of <see cref="Maximum"/>.</summary>
public class Gauge : FrameworkElement
{
    /// <summary>Identifies <see cref="Value"/>.</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(Gauge), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Identifies <see cref="Maximum"/>.</summary>
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(Gauge), new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Gets or sets the value.</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>Gets or sets the maximum.</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize) => new(double.IsInfinity(availableSize.Width) ? 120 : availableSize.Width, 16);

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext drawingContext)
    {
        var track = new Rect(RenderSize);
        drawingContext.DrawRectangle(Brushes.LightGray, null, track);
        double fraction = Maximum > 0 ? Math.Clamp(Value / Maximum, 0, 1) : 0;
        drawingContext.DrawRectangle(Brushes.SeaGreen, null, new Rect(0, 0, track.Width * fraction, track.Height));
    }
}

/// <summary>A canvas whose designer throws on purpose (the sample's fault-isolation demo).</summary>
public class BrokenPanel : Canvas
{
}

/// <summary>
/// A rack of gauge ticks: its <c>[ToolboxItemFilter]</c> lets the toolbox offer the vendor's rack parts
/// (<see cref="GaugeTick"/>) when the rack is selected, as Visual Studio matches the filters.
/// </summary>
[System.ComponentModel.ToolboxItemFilter("Vendor.Gauge.Rack", System.ComponentModel.ToolboxItemFilterType.Allow)]
public class GaugeRack : StackPanel
{
}

/// <summary>A tick of a <see cref="GaugeRack"/>: its <c>Require</c> filter makes it available only inside a rack.</summary>
[System.ComponentModel.ToolboxItemFilter("Vendor.Gauge.Rack", System.ComponentModel.ToolboxItemFilterType.Require)]
public class GaugeTick : FrameworkElement
{
    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize) => new(2, 8);
}

/// <summary>A part of the gauge's template: <c>[ToolboxItem(false)]</c> keeps it out of the toolbox.</summary>
[System.ComponentModel.ToolboxItem(false)]
public class GaugeNeedle : FrameworkElement
{
}
