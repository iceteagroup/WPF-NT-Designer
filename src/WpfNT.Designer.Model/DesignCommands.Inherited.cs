// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>
/// Commands on elements that the document's root inherits (visual inheritance). They stay in the parent that the base class
/// gives them, which may have no name and so no element in the document: their placement is worked out from the live
/// tree, not by the parent's placement adapter.
/// </summary>
public sealed partial class DesignCommands
{
    // Moves or resizes an inherited element in the parent it has.
    private static void PlaceInherited(XamlModelItem item, Rect box, bool resize)
    {
        if (item.View is not { PlatformObject: FrameworkElement live } view)
        {
            throw new InvalidOperationException($"The inherited element '{item.Name}' is not on the surface.");
        }

        Rect old = view.Bounds;
        double left = box.Left - old.Left, top = box.Top - old.Top, right = box.Right - old.Right, bottom = box.Bottom - old.Bottom;
        DependencyObject? parent = LogicalTreeHelper.GetParent(live);
        if (parent is Canvas)
        {
            if (resize)
            {
                Size(item, box, old);
            }

            Offset(item, "Canvas.Left", Canvas.GetLeft(live), "Canvas.Right", Canvas.GetRight(live), left, right);
            Offset(item, "Canvas.Top", Canvas.GetTop(live), "Canvas.Bottom", Canvas.GetBottom(live), top, bottom);
            return;
        }

        if (parent is Panel and not Grid)
        {
            if (resize)
            {
                Size(item, box, old);
            }
            else
            {
                Reorder(item, (Panel)parent, live, old, box);
            }

            return;
        }

        // In a cell: the margins of the sides that the alignment uses, and the size where the element has its own.
        bool stretchX = live.HorizontalAlignment == HorizontalAlignment.Stretch && double.IsNaN(live.Width);
        bool stretchY = live.VerticalAlignment == VerticalAlignment.Stretch && double.IsNaN(live.Height);
        if (resize && !stretchX && Differs(box.Width, old.Width))
        {
            item.SetAttributeText("Width", Format(box.Width));
        }

        if (resize && !stretchY && Differs(box.Height, old.Height))
        {
            item.SetAttributeText("Height", Format(box.Height));
        }

        Thickness m = live.Margin;
        (double l, double r) = Sides(live.HorizontalAlignment.ToString(), stretchX, left, right);
        (double t, double b) = Sides(live.VerticalAlignment.ToString(), stretchY, top, bottom);
        if (new[] { l, t, r, b }.Any(d => Differs(d, 0)))
        {
            item.SetAttributeText("Margin", string.Join(',', new[] { m.Left + l, m.Top + t, m.Right - r, m.Bottom - b }.Select(Format)));
        }
    }

    // How far the margins of two opposite sides go with the edges of the box. A centred element moves by the difference
    // of its margins; its size changes around its centre.
    private static (double Near, double Far) Sides(string alignment, bool stretched, double near, double far) => alignment switch
    {
        _ when stretched => (near, far),
        "Left" or "Top" => (near, 0),
        "Right" or "Bottom" => (0, far),
        _ => ((near + far) / 2, (near + far) / 2),
    };

    private static void Size(XamlModelItem item, Rect box, Rect old)
    {
        if (Differs(box.Width, old.Width))
        {
            item.SetAttributeText("Width", Format(box.Width));
        }

        if (Differs(box.Height, old.Height))
        {
            item.SetAttributeText("Height", Format(box.Height));
        }
    }

    // On a Canvas, from the side that the element is placed by (left and top first, as the Canvas does).
    private static void Offset(XamlModelItem item, string nearName, double nearValue, string farName, double farValue, double near, double far)
    {
        if (double.IsNaN(nearValue) && !double.IsNaN(farValue))
        {
            if (Differs(far, 0))
            {
                item.SetAttributeText(farName, Format(farValue - far));
            }
        }
        else if (Differs(near, 0))
        {
            item.SetAttributeText(nearName, Format((double.IsNaN(nearValue) ? 0 : nearValue) + near));
        }
    }

    // In a flow panel a move changes the order: x:ChildIndex is the position among the panel's children.
    private static void Reorder(XamlModelItem item, Panel panel, FrameworkElement live, Rect old, Rect box)
    {
        // The box in the panel's own coordinates, moved from where the element is now.
        Point origin = live.TranslatePoint(new Point(0, 0), panel);
        var center = new Point(origin.X + (live.ActualWidth / 2) + (box.X - old.X), origin.Y + (live.ActualHeight / 2) + (box.Y - old.Y));
        bool vertical = panel is not (StackPanel { Orientation: Orientation.Horizontal } or WrapPanel { Orientation: Orientation.Horizontal });
        int index = panel.Children.OfType<FrameworkElement>().Count(c =>
        {
            Point p = c.TranslatePoint(new Point(c.ActualWidth / 2, c.ActualHeight / 2), panel);
            return c != live && (vertical ? p.Y < center.Y : p.X < center.X);
        });
        SetChildIndex(item, index);
    }

    private static void SetChildIndex(XamlModelItem item, int index)
    {
        if (item.View?.PlatformObject is FrameworkElement live && LogicalTreeHelper.GetParent(live) is Panel panel && panel.Children.IndexOf(live) == index)
        {
            return;
        }

        string prefix = item.Service.XamlPrefix ?? throw new InvalidOperationException("The document does not declare the XAML namespace, which x:ChildIndex needs.");
        item.SetAttributeText(prefix + ":ChildIndex", index.ToString(CultureInfo.InvariantCulture));
    }

    private static bool Differs(double a, double b) => Math.Abs(a - b) > 0.5;
}
