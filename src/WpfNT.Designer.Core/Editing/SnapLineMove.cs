// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Hosting;

namespace WpfNT.Designer.Core.Editing;

/// <summary>Which elements follow a user's snap line that is moved, and where to.</summary>
public static class SnapLineMove
{
    /// <summary>
    /// The elements with an edge on the line, at their new bounds. An element whose opposite edge is on another of the
    /// lines is resized (within its size limits); any other is moved. Left where they are:
    /// <list type="bullet">
    /// <item>elements their container places (in a StackPanel and the like), and those that fill their cell or container;</item>
    /// <item>elements inside one that changes: they go along with it;</item>
    /// <item>template parts and everything else while a template is edited.</item>
    /// </list>
    /// </summary>
    /// <param name="layout">The layout.</param>
    /// <param name="vertical">Whether the line is vertical.</param>
    /// <param name="from">The line's position.</param>
    /// <param name="to">Its new position.</param>
    /// <param name="others">The positions of the other lines of the same orientation.</param>
    /// <param name="isLocked">Whether an element is locked.</param>
    /// <returns>The elements' new bounds.</returns>
    public static HostPlacement[] Plan(LayoutSnapshot layout, bool vertical, double from, double to, IReadOnlyCollection<double> others, Func<int, bool> isLocked)
    {
        double delta = to - from;
        if (layout.TemplateScope is not null || delta == 0)
        {
            return [];
        }

        var result = new List<HostPlacement>();
        foreach (HostElementLayout e in layout.Elements.OrderBy(e => e.Index))
        {
            (double near, double size) = vertical ? (e.X, e.Width) : (e.Y, e.Height);
            double far = near + size;
            bool onNear = On(near, from);
            if ((!onNear && !On(far, from)) || e.ParentIndex < 0 || e.InMenu || size <= 0
                || layout[e.ParentIndex] is not { FreeForm: true } parent || Fills(e, parent, vertical) || isLocked(e.Index)
                || result.Any(r => layout.IsWithin(e.Index, r.Index)))
            {
                continue;
            }

            if (others.Any(o => On(onNear ? far : near, o)))
            {
                double min = Math.Max(1, (vertical ? e.MinWidth : e.MinHeight) ?? 0);
                double max = Math.Max(min, (vertical ? e.MaxWidth : e.MaxHeight) ?? double.MaxValue);
                double resized = Math.Clamp(onNear ? size - delta : size + delta, min, max);
                near = onNear ? far - resized : near;
                size = resized;
            }
            else
            {
                near += delta;
            }

            result.Add(vertical ? new HostPlacement(e.Index, near, e.Y, size, e.Height) : new HostPlacement(e.Index, e.X, near, e.Width, size));
        }

        return [.. result];
    }

    private static bool On(double edge, double line) => Math.Abs(edge - line) < 0.5;

    // Stretched from edge to edge of its cell (or container): it follows the container, not a line.
    private static bool Fills(HostElementLayout e, HostElementLayout parent, bool vertical)
    {
        if ((vertical ? e.HorizontalAlignment : e.VerticalAlignment) is not (null or "Stretch" or "Fill") || (e.Cell ?? parent.ContentBox) is not { Length: 4 } box)
        {
            return false;
        }

        return vertical
            ? On(e.X, box[0]) && On(e.X + e.Width, box[0] + box[2])
            : On(e.Y, box[1]) && On(e.Y + e.Height, box[1] + box[3]);
    }
}
