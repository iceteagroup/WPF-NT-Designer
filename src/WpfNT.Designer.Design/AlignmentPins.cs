// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Design;

/// <summary>
/// Margin and alignment pins of an element in a cell (a Grid cell or a single-child container). Each side is pinned
/// or not: both sides pinned is Stretch, one side is that side's alignment, none is Center. Toggling a pin rewrites
/// the alignment and the margin so the element stays where it is; a stretched element loses its fixed size, an element
/// that stops stretching gets its current size. Call inside an editing scope.
/// </summary>
public static class AlignmentPins
{
    /// <summary>Toggles the pin on a side.</summary>
    /// <param name="item">The element.</param>
    /// <param name="side">left, top, right or bottom.</param>
    public static void Toggle(ModelItem item, string side)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.View is not { PlatformObject: FrameworkElement live } view || Cell(item, live) is not Rect cell)
        {
            throw new InvalidOperationException("Alignment pins apply to elements in a Grid cell or a single-child container.");
        }

        bool horizontal = side is "left" or "right";
        if (!horizontal && side is not ("top" or "bottom"))
        {
            throw new ArgumentException($"Unknown side '{side}'.", nameof(side));
        }

        Rect b = view.Bounds;
        Thickness m = live.Margin;
        string current = horizontal ? live.HorizontalAlignment.ToString() : live.VerticalAlignment.ToString();
        string startName = horizontal ? "Left" : "Top";
        string endName = horizontal ? "Right" : "Bottom";
        bool start = current == startName || current == "Stretch";
        bool end = current == endName || current == "Stretch";
        if (side is "left" or "top")
        {
            start = !start;
        }
        else
        {
            end = !end;
        }

        string alignment = (start, end) switch { (true, true) => "Stretch", (true, false) => startName, (false, true) => endName, _ => "Center" };
        double before = horizontal ? b.Left - cell.Left : b.Top - cell.Top;
        double after = horizontal ? cell.Right - b.Right : cell.Bottom - b.Bottom;
        double near = start ? before : 0;
        double far = end ? after : 0;
        Thickness margin = horizontal ? new Thickness(near, m.Top, far, m.Bottom) : new Thickness(m.Left, near, m.Right, far);
        string sizeName = horizontal ? "Width" : "Height";
        double size = horizontal ? b.Width : b.Height;

        item.Properties[horizontal ? "HorizontalAlignment" : "VerticalAlignment"].SetValue(alignment);
        item.Properties["Margin"].SetValue(string.Join(',', new[] { margin.Left, margin.Top, margin.Right, margin.Bottom }.Select(Format)));
        if (alignment == "Stretch")
        {
            if (item.Properties[sizeName].IsSet)
            {
                item.Properties[sizeName].ClearValue();
            }
        }
        else if (!item.Properties[sizeName].IsSet)
        {
            item.Properties[sizeName].SetValue(Format(size));
        }
    }

    /// <summary>The cell an element is aligned in, root coordinates (from its parent's view), or null.</summary>
    private static Rect? Cell(ModelItem item, FrameworkElement element)
    {
        if (item.Parent?.View is not { } parent)
        {
            return null;
        }

        if (element.Parent is Grid grid)
        {
            Rect g = parent.Bounds;
            double[] xs = Edges(grid.ColumnDefinitions.Select(c => c.ActualWidth), g.X, g.Width);
            double[] ys = Edges(grid.RowDefinitions.Select(r => r.ActualHeight), g.Y, g.Height);
            int c0 = Math.Clamp(Grid.GetColumn(element), 0, xs.Length - 2);
            int c1 = Math.Clamp(c0 + Grid.GetColumnSpan(element), c0 + 1, xs.Length - 1);
            int r0 = Math.Clamp(Grid.GetRow(element), 0, ys.Length - 2);
            int r1 = Math.Clamp(r0 + Grid.GetRowSpan(element), r0 + 1, ys.Length - 1);
            return new Rect(xs[c0], ys[r0], xs[c1] - xs[c0], ys[r1] - ys[r0]);
        }

        return element.Parent is Decorator or ContentControl ? parent.ContentBounds : null;
    }

    private static double[] Edges(IEnumerable<double> sizes, double origin, double total)
    {
        var edges = new List<double> { origin };
        foreach (double size in sizes)
        {
            edges.Add(edges[^1] + size);
        }

        if (edges.Count == 1)
        {
            edges.Add(origin + total);
        }

        return [.. edges];
    }

    private static string Format(double value) => (Math.Round(value) + 0d).ToString("0", CultureInfo.InvariantCulture); // + 0d: -0 is written 0
}
