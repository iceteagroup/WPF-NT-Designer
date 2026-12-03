// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CustomControls;

/// <summary>The outline of a <see cref="Badge"/>.</summary>
public enum BadgeShape
{
    /// <summary>Rounded corners (the default).</summary>
    Rounded,

    /// <summary>Square corners.</summary>
    Square,

    /// <summary>Fully rounded ends.</summary>
    Pill,
}

/// <summary>
/// A badge: a coloured, rounded box with a level number. Tests change its colour and rebuild. Its Shape has an extended
/// editor in the design assembly (Design/, Phase 16d).
/// </summary>
[System.ComponentModel.Description("A coloured badge with a level number.")]
[System.Drawing.ToolboxBitmap(typeof(Badge), "Badge.png")]
public class Badge : Border
{
    /// <summary>The badge level.</summary>
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(int), typeof(Badge), new FrameworkPropertyMetadata(3, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The badge's outline.</summary>
    public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(
        nameof(Shape), typeof(BadgeShape), typeof(Badge), new FrameworkPropertyMetadata(BadgeShape.Rounded, OnShapeChanged));

    /// <summary>Initializes a new instance of the <see cref="Badge"/> class.</summary>
    public Badge()
    {
        Width = 160;
        Height = 80;
        CornerRadius = new CornerRadius(12);
        Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x14, 0x3C)); // BadgeColor
        BorderBrush = Brushes.Black;
        BorderThickness = new Thickness(2);
    }

    /// <summary>Gets or sets the badge level.</summary>
    public int Level
    {
        get => (int)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    /// <summary>Gets or sets the badge's outline.</summary>
    public BadgeShape Shape
    {
        get => (BadgeShape)GetValue(ShapeProperty);
        set => SetValue(ShapeProperty, value);
    }

    private static void OnShapeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((Badge)d).CornerRadius = (BadgeShape)e.NewValue switch
        {
            BadgeShape.Square => new CornerRadius(0),
            BadgeShape.Pill => new CornerRadius(40),
            _ => new CornerRadius(12),
        };
}
