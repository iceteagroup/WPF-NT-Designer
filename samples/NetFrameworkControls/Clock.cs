// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace NetFrameworkControls;

/// <summary>
/// A clock face with a caption, drawn in <see cref="OnRender"/>. Its time comes from a <see cref="System.TimeProvider"/>
/// (Microsoft.Bcl.TimeProvider on .NET Framework, the runtime's own type on .NET).
/// </summary>
[System.ComponentModel.Description("A clock face with a caption (.NET Framework 4.8).")]
public class Clock : FrameworkElement
{
    /// <summary>The caption under the face.</summary>
    public static readonly DependencyProperty CaptionProperty = DependencyProperty.Register(
        nameof(Caption), typeof(string), typeof(Clock), new FrameworkPropertyMetadata("Clock", FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The face color.</summary>
    public static readonly DependencyProperty FaceProperty = DependencyProperty.Register(
        nameof(Face), typeof(Brush), typeof(Clock), new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Initializes a new instance of the <see cref="Clock"/> class.</summary>
    public Clock()
    {
        Width = 120;
        Height = 140;
    }

    /// <summary>Gets or sets the caption.</summary>
    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    /// <summary>Gets or sets the face color.</summary>
    public Brush Face
    {
        get => (Brush)GetValue(FaceProperty);
        set => SetValue(FaceProperty, value);
    }

    /// <summary>Gets or sets where the time comes from.</summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>Gets the name of the assembly that defines <see cref="System.TimeProvider"/> in this process.</summary>
    public static string TimeProviderAssembly => typeof(TimeProvider).Assembly.GetName().Name ?? string.Empty;

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext drawingContext)
    {
        double size = Math.Min(ActualWidth, ActualHeight - 20);
        var center = new Point(ActualWidth / 2, size / 2);
        drawingContext.DrawEllipse(Face, new Pen(Brushes.Black, 2), center, size / 2 - 2, size / 2 - 2);
        DateTimeOffset now = Time.GetLocalNow();
        double minutes = now.Minute * Math.PI / 30;
        double hours = ((now.Hour % 12) + (now.Minute / 60.0)) * Math.PI / 6;
        var pen = new Pen(Brushes.White, 3);
        drawingContext.DrawLine(pen, center, new Point(center.X + (Math.Sin(hours) * size * 0.25), center.Y - (Math.Cos(hours) * size * 0.25)));
        drawingContext.DrawLine(pen, center, new Point(center.X + (Math.Sin(minutes) * size * 0.4), center.Y - (Math.Cos(minutes) * size * 0.4)));
        var text = new FormattedText(Caption, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 13, Brushes.Black, 1.0);
        drawingContext.DrawText(text, new Point((ActualWidth - text.Width) / 2, size + 2));
    }
}
