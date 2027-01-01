// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Core.Editing;

/// <summary>
/// Snap lines for a drag, with WinForms <c>SnapLine</c> semantics (edges, margins, padding, text baseline). Each line's
/// <see cref="SnapLine.Type"/> names the edge of the dragged box it attracts (<c>left</c>, <c>right</c>, <c>top</c>,
/// <c>bottom</c>, <c>baseline</c>) and <see cref="SnapLine.Filter"/> says why (<c>edge</c>, <c>margin</c>,
/// <c>padding</c>, <c>baseline</c>, <c>custom</c>, <c>user</c>), so the client snaps by matching types only:
/// <list type="bullet">
/// <item>a sibling's left edge attracts the dragged left edge, and so on for every edge;</item>
/// <item>a sibling's right edge plus <see cref="Spacing"/> attracts the dragged left edge (and the other three sides alike);</item>
/// <item>the container's content box inset by <see cref="Spacing"/> attracts the matching dragged edge;</item>
/// <item>a sibling's text baseline attracts the dragged baseline (a snap line provider's baseline replaces the measured one);</item>
/// <item>the lines a sibling's snap line providers declare (<c>custom</c>) attract the dragged edge of their type;</item>
/// <item>the user's own lines (<c>user</c>, <see cref="BuildUser"/>) attract the edges of their orientation.</item>
/// </list>
/// </summary>
public static class SnapLineBuilder
{
    /// <summary>The standard spacing between controls and from a container's edge, in design units.</summary>
    public const double Spacing = 8;

    /// <summary>Builds the snap lines of the elements near the dragged ones, in <paramref name="container"/>.</summary>
    public static SnapLine[] Build(LayoutSnapshot layout, IReadOnlyCollection<int> dragged, int container)
    {
        var lines = new List<SnapLine>();
        if (layout[container] is { } parent && parent.ContentBox is [double cx, double cy, double cw, double ch])
        {
            string pid = ComponentIds.Of(parent.Index);
            lines.Add(Line(pid, SnapLineOrientation.Vertical, cx + Spacing, "left", "padding"));
            lines.Add(Line(pid, SnapLineOrientation.Vertical, cx + cw - Spacing, "right", "padding"));
            lines.Add(Line(pid, SnapLineOrientation.Horizontal, cy + Spacing, "top", "padding"));
            lines.Add(Line(pid, SnapLineOrientation.Horizontal, cy + ch - Spacing, "bottom", "padding"));
        }

        foreach (HostElementLayout sibling in layout.ChildrenOf(container))
        {
            if (dragged.Any(d => layout.IsWithin(sibling.Index, d)) || sibling.Width <= 0 || sibling.Height <= 0)
            {
                continue;
            }

            string id = ComponentIds.Of(sibling.Index);
            double left = sibling.X;
            double right = sibling.X + sibling.Width;
            double top = sibling.Y;
            double bottom = sibling.Y + sibling.Height;
            lines.Add(Line(id, SnapLineOrientation.Vertical, left, "left", "edge"));
            lines.Add(Line(id, SnapLineOrientation.Vertical, right, "right", "edge"));
            lines.Add(Line(id, SnapLineOrientation.Horizontal, top, "top", "edge"));
            lines.Add(Line(id, SnapLineOrientation.Horizontal, bottom, "bottom", "edge"));
            lines.Add(Line(id, SnapLineOrientation.Vertical, right + Spacing, "left", "margin"));
            lines.Add(Line(id, SnapLineOrientation.Vertical, left - Spacing, "right", "margin"));
            lines.Add(Line(id, SnapLineOrientation.Horizontal, bottom + Spacing, "top", "margin"));
            lines.Add(Line(id, SnapLineOrientation.Horizontal, top - Spacing, "bottom", "margin"));
            if (sibling.Baseline is double baseline)
            {
                lines.Add(Line(id, SnapLineOrientation.Horizontal, top + baseline, "baseline", "baseline"));
            }

            foreach (HostSnapLine custom in sibling.SnapLines ?? [])
            {
                switch (custom.Type)
                {
                    case "left" or "right":
                        lines.Add(Line(id, SnapLineOrientation.Vertical, left + custom.Offset, custom.Type, "custom"));
                        break;
                    case "top" or "bottom":
                        lines.Add(Line(id, SnapLineOrientation.Horizontal, top + custom.Offset, custom.Type, "custom"));
                        break;
                }
            }
        }

        return [.. lines];
    }

    /// <summary>The component id of the user's own lines: no element's.</summary>
    public const string UserLineId = "$user";

    /// <summary>Builds the snap lines of the lines the user placed from the rulers: each attracts both edges of its orientation.</summary>
    public static IEnumerable<SnapLine> BuildUser(IEnumerable<(bool Vertical, double Position)> lines) =>
        lines.SelectMany(l => l.Vertical
            ? new[] { Line(UserLineId, SnapLineOrientation.Vertical, l.Position, "left", "user"), Line(UserLineId, SnapLineOrientation.Vertical, l.Position, "right", "user") }
            : [Line(UserLineId, SnapLineOrientation.Horizontal, l.Position, "top", "user"), Line(UserLineId, SnapLineOrientation.Horizontal, l.Position, "bottom", "user")]);

    private static SnapLine Line(string id, SnapLineOrientation orientation, double offset, string type, string filter) =>
        new() { ComponentId = id, Orientation = orientation, Offset = Math.Round(offset, 2), Type = type, Filter = filter };
}
