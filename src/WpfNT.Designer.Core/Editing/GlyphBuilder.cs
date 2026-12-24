// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Core.Editing;

/// <summary>
/// Builds the selection glyphs the client draws and hit-tests. Grab handles
/// are points (zero-size rectangles at the handle's position): the client draws them at a constant size in screen
/// pixels, so they do not grow with zoom.
/// </summary>
public static class GlyphBuilder
{
    /// <summary>The handles of a resizable element, with their CSS cursors.</summary>
    public static readonly IReadOnlyList<(string Name, double Fx, double Fy, string Cursor)> Handles =
    [
        ("topLeft", 0, 0, "nwse-resize"), ("top", 0.5, 0, "ns-resize"), ("topRight", 1, 0, "nesw-resize"),
        ("right", 1, 0.5, "ew-resize"), ("bottomRight", 1, 1, "nwse-resize"), ("bottom", 0.5, 1, "ns-resize"),
        ("bottomLeft", 0, 1, "nesw-resize"), ("left", 0, 0.5, "ew-resize"),
    ];

    /// <summary>Handles of the root: it can only grow or shrink to the right and down.</summary>
    public static readonly IReadOnlySet<string> RootHandles = new HashSet<string>(StringComparer.Ordinal) { "right", "bottomRight", "bottom" };

    /// <summary>Builds glyphs for a selection; the first index is the primary selection.</summary>
    public static Glyph[] Build(LayoutSnapshot layout, IReadOnlyList<int> selection) => Build(layout, selection, null);

    /// <summary>
    /// Builds glyphs for a selection; the first index is the primary selection. A locked element (Phase 16m,
    /// <c>d:IsLocked</c>) gets its border and a padlock (a point at its top-left corner; the client draws it just
    /// outside), but no grab handles, alignment pins or smart tag: it can be selected but not changed on the surface.
    /// An inherited element (visual inheritance) has a mark at its bottom-left corner.
    /// </summary>
    public static Glyph[] Build(LayoutSnapshot layout, IReadOnlyList<int> selection, Func<int, bool>? isLocked, Func<int, bool>? isInherited = null)
    {
        var glyphs = new List<Glyph>();
        // The design borders first, under everything: every borderless container but the root has one, selected or not.
        foreach (HostElementLayout e in layout.Elements)
        {
            if (e.ShowsDesignBorder && e.ParentIndex >= 0 && e.Width > 0 && e.Height > 0)
            {
                string id = ComponentIds.Of(e.Index);
                glyphs.Add(new Glyph { Id = $"{id}/designBorder", Kind = GlyphKind.DesignBorder, Rect = new Rect { X = e.X, Y = e.Y, Width = e.Width, Height = e.Height }, Cursor = "default", ComponentId = id, IsPrimary = false });
            }
        }

        for (int i = 0; i < selection.Count; i++)
        {
            if (layout[selection[i]] is not { } e)
            {
                continue;
            }

            string id = ComponentIds.Of(e.Index);
            bool primary = i == 0;
            var rect = new Rect { X = e.X, Y = e.Y, Width = e.Width, Height = e.Height };
            glyphs.Add(new Glyph { Id = $"{id}/border", Kind = GlyphKind.SelectionBorder, Rect = rect, Cursor = "move", ComponentId = id, IsPrimary = primary });
            if (isInherited?.Invoke(e.Index) == true)
            {
                glyphs.Add(new Glyph { Id = $"{id}/inherited", Kind = GlyphKind.Inherited, Rect = new Rect { X = e.X, Y = e.Y + e.Height, Width = 0, Height = 0 }, Cursor = "default", ComponentId = id, IsPrimary = primary });
            }

            if (isLocked?.Invoke(e.Index) == true)
            {
                glyphs.Add(new Glyph { Id = $"{id}/lock", Kind = GlyphKind.Lock, Rect = new Rect { X = e.X, Y = e.Y, Width = 0, Height = 0 }, Cursor = "default", ComponentId = id, IsPrimary = primary });
                continue;
            }

            if (!primary)
            {
                continue;
            }

            bool isRoot = e.ParentIndex < 0;
            foreach ((string name, double fx, double fy, string cursor) in Handles)
            {
                if (isRoot && !RootHandles.Contains(name))
                {
                    continue;
                }

                glyphs.Add(new Glyph
                {
                    Id = $"{id}/{name}",
                    Kind = GlyphKind.GrabHandle,
                    Rect = new Rect { X = e.X + (fx * e.Width), Y = e.Y + (fy * e.Height), Width = 0, Height = 0 },
                    Cursor = cursor,
                    ComponentId = id,
                    IsPrimary = true,
                    Handle = name,
                });
            }

            if (e.Cell is [double cx, double cy, double cw, double ch] && !isRoot)
            {
                // Alignment pins: a line from each side to the cell edge; on when the element is aligned to that side.
                double midX = e.X + (e.Width / 2);
                double midY = e.Y + (e.Height / 2);
                (string Side, Rect Line, bool On)[] pins =
                [
                    ("left", new Rect { X = cx, Y = midY, Width = Math.Max(0, e.X - cx), Height = 0 }, e.HorizontalAlignment is "Left" or "Stretch"),
                    ("right", new Rect { X = e.X + e.Width, Y = midY, Width = Math.Max(0, cx + cw - e.X - e.Width), Height = 0 }, e.HorizontalAlignment is "Right" or "Stretch"),
                    ("top", new Rect { X = midX, Y = cy, Width = 0, Height = Math.Max(0, e.Y - cy) }, e.VerticalAlignment is "Top" or "Stretch"),
                    ("bottom", new Rect { X = midX, Y = e.Y + e.Height, Width = 0, Height = Math.Max(0, cy + ch - e.Y - e.Height) }, e.VerticalAlignment is "Bottom" or "Stretch"),
                ];
                foreach ((string side, Rect line, bool on) in pins)
                {
                    glyphs.Add(new Glyph { Id = $"{id}/pin-{side}", Kind = GlyphKind.AlignmentPin, Rect = line, Cursor = "pointer", ComponentId = id, IsPrimary = true, Handle = side, Active = on });
                }
            }

            if (!isRoot && e.IsPanel)
            {
                // A selected panel's move handle (Phase 16l): a point at its top-left corner; the client draws a
                // four-way arrow just above it, which drags the panel (a press inside an unselected panel draws a
                // marquee instead).
                glyphs.Add(new Glyph
                {
                    Id = $"{id}/containerMove",
                    Kind = GlyphKind.ContainerMove,
                    Rect = new Rect { X = e.X, Y = e.Y, Width = 0, Height = 0 },
                    Cursor = "move",
                    ComponentId = id,
                    IsPrimary = true,
                });
            }

            if (e.HasActions)
            {
                // The smart tag: a point at the top-right corner; the client draws its button just outside.
                glyphs.Add(new Glyph
                {
                    Id = $"{id}/smartTag",
                    Kind = GlyphKind.SmartTag,
                    Rect = new Rect { X = e.X + e.Width, Y = e.Y, Width = 0, Height = 0 },
                    Cursor = "pointer",
                    ComponentId = id,
                    IsPrimary = true,
                });
            }
        }

        return [.. glyphs];
    }
}
