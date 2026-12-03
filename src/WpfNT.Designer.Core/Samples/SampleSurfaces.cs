// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WpfNT.Designer.Core.Samples;

/// <summary>
/// Design surfaces built in code, for rendering and streaming before XAML can be loaded (Phase 2; real documents
/// come with serialization in Phase 4). They are opened as <c>sample:&lt;name&gt;</c>. Every sample has an opaque
/// background so that rendered pixels compare exactly after the client converts them to straight alpha.
/// </summary>
public static class SampleSurfaces
{
    /// <summary>The URI scheme prefix of sample documents.</summary>
    public const string Prefix = "sample:";

    /// <summary>Gets the names of the samples.</summary>
    public static IReadOnlyList<string> Names { get; } = ["basic", "large"];

    /// <summary>Creates a sample surface. Call on the UI thread.</summary>
    /// <param name="name">The sample name (see <see cref="Names"/>).</param>
    /// <returns>The root element, or null for an unknown name.</returns>
    public static FrameworkElement? Create(string name) => name switch
    {
        "basic" => Basic(),
        "large" => Large(),
        _ => null,
    };

    // 800 × 600: shapes, text and common controls.
    private static FrameworkElement Basic()
    {
        var root = new Grid { Width = 800, Height = 600, Background = Brushes.White };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new StackPanel { Margin = new Thickness(24) };
        left.Children.Add(new TextBlock { Text = "Customer", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
        left.Children.Add(new Label { Content = "Name" });
        left.Children.Add(new TextBox { Text = "Ada Lovelace", Width = 240, HorizontalAlignment = HorizontalAlignment.Left });
        left.Children.Add(new CheckBox { Content = "Active", IsChecked = true, Margin = new Thickness(0, 12, 0, 0) });
        left.Children.Add(new Slider { Width = 240, Value = 4, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 24, 0, 0) };
        buttons.Children.Add(new Button { Content = "Save", Width = 96, Margin = new Thickness(0, 0, 8, 0) });
        buttons.Children.Add(new Button { Content = "Cancel", Width = 96 });
        left.Children.Add(buttons);
        root.Children.Add(left);

        var canvas = new Canvas { Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF6, 0xFA)), Margin = new Thickness(24) };
        Grid.SetColumn(canvas, 1);
        var rectangle = new Rectangle { Width = 160, Height = 100, Fill = Brushes.SteelBlue, Stroke = Brushes.Navy, StrokeThickness = 2 };
        Canvas.SetLeft(rectangle, 24);
        Canvas.SetTop(rectangle, 24);
        var ellipse = new Ellipse { Width = 120, Height = 120, Fill = Brushes.Orange };
        Canvas.SetLeft(ellipse, 180);
        Canvas.SetTop(ellipse, 160);
        var line = new Line { X1 = 20, Y1 = 400, X2 = 320, Y2 = 320, Stroke = Brushes.DarkGreen, StrokeThickness = 3 };
        canvas.Children.Add(rectangle);
        canvas.Children.Add(ellipse);
        canvas.Children.Add(line);
        root.Children.Add(canvas);
        return root;
    }

    // 1920 × 1080: a grid of tiles, for full-frame timing.
    private static FrameworkElement Large()
    {
        var root = new Canvas { Width = 1920, Height = 1080, Background = Brushes.White };
        for (int row = 0; row < 9; row++)
        {
            for (int column = 0; column < 16; column++)
            {
                byte shade = (byte)(40 + ((row * 16 + column) * 3 % 200));
                var tile = new Border
                {
                    Width = 110,
                    Height = 110,
                    Background = new SolidColorBrush(Color.FromRgb(shade, (byte)(255 - shade), 180)),
                    CornerRadius = new CornerRadius(8),
                    Child = new TextBlock { Text = $"{row},{column}", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                Canvas.SetLeft(tile, 8 + (column * 119));
                Canvas.SetTop(tile, 8 + (row * 119));
                root.Children.Add(tile);
            }
        }

        return root;
    }
}
