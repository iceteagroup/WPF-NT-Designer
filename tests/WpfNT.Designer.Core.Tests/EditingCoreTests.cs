// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Editing;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Core.Tests;

/// <summary>Snap lines (edges, margins, padding, baselines), glyphs, hit testing and placement adapters.</summary>
public sealed class EditingCoreTests
{
    // Root Canvas (0,0 400x300, content inset 0) with two children:
    //   e1 Button  at (20,30) 80x24, baseline 17
    //   e2 TextBox at (150,30) 100x24
    //   e3 Grid    at (20,100) 300x150 with columns at 20,120,320 and rows at 100,150,250
    private static LayoutSnapshot Layout() => new(
    [
        new HostElementLayout { Index = 0, ParentIndex = -1, TypeName = "Canvas", X = 0, Y = 0, Width = 400, Height = 300, Margin = [0, 0, 0, 0], Container = HostContainerKind.Canvas, ContentBox = [0, 0, 400, 300] },
        new HostElementLayout { Index = 1, ParentIndex = 0, TypeName = "Button", X = 20, Y = 30, Width = 80, Height = 24, Margin = [0, 0, 0, 0], Baseline = 17, Container = HostContainerKind.Content, ContentBox = [21, 31, 78, 22] },
        new HostElementLayout { Index = 2, ParentIndex = 0, TypeName = "TextBox", X = 150, Y = 30, Width = 100, Height = 24, Margin = [0, 0, 0, 0], Container = HostContainerKind.None },
        new HostElementLayout { Index = 3, ParentIndex = 0, TypeName = "Grid", X = 20, Y = 100, Width = 300, Height = 150, Margin = [0, 0, 0, 0], Container = HostContainerKind.Grid, ContentBox = [20, 100, 300, 150], Columns = [20, 120, 320], Rows = [100, 150, 250] },
    ]);

    private static SnapLine[] Lines(string type, string filter, SnapLine[] all) => [.. all.Where(l => l.Type == type && l.Filter == filter)];

    [Fact]
    public void EdgeLinesOfSiblingsAttractTheSameEdge()
    {
        SnapLine[] lines = SnapLineBuilder.Build(Layout(), [2], 0);
        Assert.Contains(lines, l => l.ComponentId == "e1" && l.Type == "left" && l.Offset == 20 && l.Orientation == SnapLineOrientation.Vertical);
        Assert.Contains(lines, l => l.ComponentId == "e1" && l.Type == "right" && l.Offset == 100);
        Assert.Contains(lines, l => l.ComponentId == "e1" && l.Type == "top" && l.Offset == 30 && l.Orientation == SnapLineOrientation.Horizontal);
        Assert.Contains(lines, l => l.ComponentId == "e1" && l.Type == "bottom" && l.Offset == 54);
    }

    [Fact]
    public void MarginLinesKeepTheStandardSpacing()
    {
        SnapLine[] lines = SnapLineBuilder.Build(Layout(), [2], 0);
        Assert.Contains(Lines("left", "margin", lines), l => l.ComponentId == "e1" && l.Offset == 108);   // right of e1 + 8
        Assert.Contains(Lines("right", "margin", lines), l => l.ComponentId == "e1" && l.Offset == 12);   // left of e1 - 8
        Assert.Contains(Lines("top", "margin", lines), l => l.ComponentId == "e1" && l.Offset == 62);     // bottom + 8
        Assert.Contains(Lines("bottom", "margin", lines), l => l.ComponentId == "e1" && l.Offset == 22);  // top - 8
    }

    [Fact]
    public void PaddingLinesInsetTheContainer()
    {
        SnapLine[] padding = [.. SnapLineBuilder.Build(Layout(), [2], 0).Where(l => l.Filter == "padding")];
        Assert.Equal(
            [("left", 8.0), ("right", 392.0), ("top", 8.0), ("bottom", 292.0)],
            padding.Select(l => (l.Type, l.Offset)));
        Assert.All(padding, l => Assert.Equal("e0", l.ComponentId));
    }

    [Fact]
    public void BaselinesComeFromElementsWithText()
    {
        SnapLine[] baselines = Lines("baseline", "baseline", SnapLineBuilder.Build(Layout(), [2], 0));
        SnapLine line = Assert.Single(baselines);
        Assert.Equal(("e1", 47.0), (line.ComponentId, line.Offset)); // top 30 + baseline 17
    }

    [Fact]
    public void LinesASiblingDeclaresAttractTheDraggedEdgeOfTheirType()
    {
        LayoutSnapshot layout = Layout();
        HostElementLayout button = layout[1]! with
        {
            SnapLines = [new HostSnapLine { Type = "left", Offset = 6 }, new HostSnapLine { Type = "top", Offset = 4 }, new HostSnapLine { Type = "baseline", Offset = 15 }],
        };
        LayoutSnapshot declared = new([.. layout.Elements.Select(e => e.Index == 1 ? button : e)]);
        SnapLine[] custom = [.. SnapLineBuilder.Build(declared, [2], 0).Where(l => l.Filter == "custom")];
        Assert.Equal(
            [("left", SnapLineOrientation.Vertical, 26.0), ("top", SnapLineOrientation.Horizontal, 34.0)],
            custom.Select(l => (l.Type, l.Orientation, l.Offset)));
        Assert.All(custom, l => Assert.Equal("e1", l.ComponentId));
        Assert.DoesNotContain(SnapLineBuilder.Build(declared, [1], 0), l => l.Filter == "custom");
    }

    [Fact]
    public void DraggedElementsAndTheirContentHaveNoLines()
    {
        SnapLine[] lines = SnapLineBuilder.Build(Layout(), [1, 3], 0);
        Assert.DoesNotContain(lines, l => l.ComponentId is "e1" or "e3");
        Assert.Contains(lines, l => l.ComponentId == "e2");
    }

    [Fact]
    public void GlyphsHaveHandlesOnlyOnThePrimarySelection()
    {
        Glyph[] glyphs = GlyphBuilder.Build(Layout(), [1, 2]);
        Assert.Equal(2, glyphs.Count(g => g.Kind == GlyphKind.SelectionBorder));
        Glyph[] handles = [.. glyphs.Where(g => g.Kind == GlyphKind.GrabHandle)];
        Assert.Equal(8, handles.Length);
        Assert.All(handles, h => Assert.Equal("e1", h.ComponentId));
        Glyph bottomRight = handles.Single(h => h.Handle == "bottomRight");
        Assert.Equal((100.0, 54.0, 0.0, 0.0), (bottomRight.Rect.X, bottomRight.Rect.Y, bottomRight.Rect.Width, bottomRight.Rect.Height));
        Assert.Equal("nwse-resize", bottomRight.Cursor);
    }

    [Fact]
    public void ALockedElementHasAPadlockAndNoHandles()
    {
        // Phase 16m: d:IsLocked. The border and a padlock at the top-left corner; nothing to grab.
        Glyph[] glyphs = GlyphBuilder.Build(Layout(), [1, 2], index => index == 1);
        Assert.DoesNotContain(glyphs, g => g.Kind == GlyphKind.GrabHandle);
        Glyph padlock = Assert.Single(glyphs, g => g.Kind == GlyphKind.Lock);
        Assert.Equal(("e1", true, 20.0, 30.0), (padlock.ComponentId, padlock.IsPrimary, padlock.Rect.X, padlock.Rect.Y));
        Assert.Equal(2, glyphs.Count(g => g.Kind == GlyphKind.SelectionBorder));
    }

    [Fact]
    public void BorderlessContainersHaveADesignBorder_SelectedOrNot_ButNotTheRoot()
    {
        LayoutSnapshot layout = new(
        [
            new HostElementLayout { Index = 0, ParentIndex = -1, TypeName = "Grid", X = 0, Y = 0, Width = 400, Height = 300, Margin = [0, 0, 0, 0], Container = HostContainerKind.Panel, ShowsDesignBorder = true },
            new HostElementLayout { Index = 1, ParentIndex = 0, TypeName = "StackPanel", X = 20, Y = 30, Width = 100, Height = 80, Margin = [0, 0, 0, 0], Container = HostContainerKind.Panel, ShowsDesignBorder = true },
            new HostElementLayout { Index = 2, ParentIndex = 0, TypeName = "Button", X = 150, Y = 30, Width = 80, Height = 24, Margin = [0, 0, 0, 0], Container = HostContainerKind.None },
        ]);
        Glyph border = Assert.Single(GlyphBuilder.Build(layout, [2]), g => g.Kind == GlyphKind.DesignBorder);
        Assert.Equal(("e1", false, 20.0, 30.0, 100.0, 80.0), (border.ComponentId, border.IsPrimary, border.Rect.X, border.Rect.Y, border.Rect.Width, border.Rect.Height));
        Assert.Single(GlyphBuilder.Build(layout, []), g => g.Kind == GlyphKind.DesignBorder);
    }

    [Fact]
    public void TheRootOnlyResizesRightAndDown()
    {
        Glyph[] handles = [.. GlyphBuilder.Build(Layout(), [0]).Where(g => g.Kind == GlyphKind.GrabHandle)];
        Assert.Equal(["right", "bottomRight", "bottom"], handles.Select(h => h.Handle));
    }

    [Fact]
    public void HitTestFindsTheInnermostElement()
    {
        LayoutSnapshot layout = Layout();
        Assert.Equal(1, layout.HitTest(30, 40)?.Index);
        Assert.Equal(3, layout.HitTest(200, 200)?.Index);
        Assert.Equal(0, layout.HitTest(390, 10)?.Index);
        Assert.Null(layout.HitTest(500, 10));
        Assert.Equal(3, layout.ContainerAt(200, 200, [])?.Index);
        Assert.Equal(0, layout.ContainerAt(200, 200, [3])?.Index);
    }

    [Fact]
    public void ComponentIdsRoundTrip()
    {
        Assert.Equal("e12", ComponentIds.Of(12));
        Assert.Equal(12, ComponentIds.Parse("e12"));
        Assert.Equal(-1, ComponentIds.Parse("x12"));
        Assert.Equal(-1, ComponentIds.Parse("e"));
    }
}
