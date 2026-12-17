// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Design;

/// <summary>Shared helpers of the built-in placement adapters.</summary>
internal static class Place
{
    /// <summary>Formats design units as written in XAML (whole units at 100%).</summary>
    public static string Format(double value) => (Math.Round(value) + 0d).ToString("0", CultureInfo.InvariantCulture); // + 0d: -0 is written 0

    public static Thickness MarginOf(ModelItem item) => item.View?.Margin ?? default;

    /// <summary>
    /// The margin as the source has it now: none when it is not set (also when an edit just removed it), the written
    /// value otherwise, and the live margin for a value written as a markup extension.
    /// </summary>
    public static Thickness SourceMarginOf(ModelItem item)
    {
        string? text = item.Properties["Margin"].SourceText;
        if (string.IsNullOrWhiteSpace(text))
        {
            return default;
        }

        try
        {
            return text.TrimStart().StartsWith('{') ? MarginOf(item) : (Thickness)new ThicknessConverter().ConvertFromInvariantString(text)!;
        }
        catch (FormatException)
        {
            return MarginOf(item);
        }
    }

    /// <summary>
    /// Writes Width/Height when forced, or when resized or already set and that dimension changes: as in Visual Studio,
    /// a move or nudge leaves the size alone (a {StaticResource} or binding stays), and a handle that drags one side
    /// writes only that dimension.
    /// </summary>
    public static void Size(PlacementRequest r, bool force)
    {
        ModelItem item = r.Item;
        if (force || ((r.IsResize || item.Properties["Width"].IsSet) && Changes(item, r.Bounds.Width, width: true)))
        {
            item.Properties["Width"].SetValue(Format(r.Bounds.Width));
        }

        if (force || ((r.IsResize || item.Properties["Height"].IsSet) && Changes(item, r.Bounds.Height, width: false)))
        {
            item.Properties["Height"].SetValue(Format(r.Bounds.Height));
        }
    }

    /// <summary>Whether a width or height differs from the element's laid-out one (or the element is not laid out yet).</summary>
    public static bool Changes(ModelItem item, double value, bool width) =>
        item.View is not { } view || Math.Abs((width ? view.Bounds.Width : view.Bounds.Height) - value) >= 0.5;

    public static Rect ContentOf(ModelItem panel) => panel.View?.ContentBounds ?? panel.View?.Bounds ?? default;
}

/// <summary>Canvas: <c>Canvas.Left</c>/<c>Canvas.Top</c> (the margin stays as it is).</summary>
public sealed class CanvasPlacementAdapter : PlacementAdapter
{
    private static readonly PropertyIdentifier[] Attached =
    [
        PropertyIdentifier.Attached(typeof(Canvas), "Left"), PropertyIdentifier.Attached(typeof(Canvas), "Top"),
        PropertyIdentifier.Attached(typeof(Canvas), "Right"), PropertyIdentifier.Attached(typeof(Canvas), "Bottom"),
    ];

    /// <inheritdoc/>
    public override bool IsFreeForm => true;

    /// <inheritdoc/>
    public override IEnumerable<PropertyIdentifier> GetAttachedProperties(ModelItem panel) => Attached;

    /// <inheritdoc/>
    public override void SetPosition(ModelItem panel, PlacementRequest request)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(request);
        Rect content = Place.ContentOf(panel);
        Thickness margin = Place.SourceMarginOf(request.Item);
        request.Item.Properties[typeof(Canvas), "Left"].SetValue(Place.Format(request.Bounds.X - content.X - margin.Left));
        request.Item.Properties[typeof(Canvas), "Top"].SetValue(Place.Format(request.Bounds.Y - content.Y - margin.Top));
        Place.Size(request, force: false);
    }
}

/// <summary>
/// Grid: <c>Grid.Row</c>/<c>Grid.Column</c> from the cell under the element's top-left corner, then a <c>Margin</c> from
/// that cell's corner with left/top alignment when an element is dropped or comes from
/// another panel; a stretched element then gets an explicit size so it keeps its size once aligned. A move, nudge or
/// resize inside the same Grid keeps the element's alignment and changes only its margin, cell and spans. Single-child
/// containers use the same rule with one cell.
/// </summary>
public class GridPlacementAdapter : PlacementAdapter
{
    private static readonly PropertyIdentifier[] Attached =
    [
        PropertyIdentifier.Attached(typeof(Grid), "Row"), PropertyIdentifier.Attached(typeof(Grid), "Column"),
        PropertyIdentifier.Attached(typeof(Grid), "RowSpan"), PropertyIdentifier.Attached(typeof(Grid), "ColumnSpan"),
    ];

    /// <inheritdoc/>
    public override bool IsFreeForm => true;

    /// <summary>Gets a value indicating whether the panel has rows and columns (false for single-child containers).</summary>
    protected virtual bool HasCells => true;

    /// <inheritdoc/>
    public override IEnumerable<PropertyIdentifier> GetAttachedProperties(ModelItem panel) => HasCells ? Attached : [];

    /// <inheritdoc/>
    public override void SetPosition(ModelItem panel, PlacementRequest request)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(request);
        Rect content = Place.ContentOf(panel);
        (double[] columns, double[] rows) = HasCells && panel.View?.PlatformObject is Grid grid ? Tracks(grid, content) : ([content.Left, content.Right], [content.Top, content.Bottom]);
        int column = Track(columns, request.Bounds.X);
        int row = Track(rows, request.Bounds.Y);
        ModelItem item = request.Item;
        if (IsChildOf(item, panel))
        {
            // A move, nudge or resize inside the same panel: the element keeps its alignment, a stretched
            // element stays stretched; the cell and the spans follow the element's extent; only the margin sides the
            // alignment uses change, and a size only when it was written or the element was resized and is not stretched.
            int lastColumn = Math.Max(column, Track(columns, request.Bounds.Right - 1));
            int lastRow = Math.Max(row, Track(rows, request.Bounds.Bottom - 1));
            if (HasCells)
            {
                Cell(item.Properties[typeof(Grid), "Column"], column);
                Cell(item.Properties[typeof(Grid), "Row"], row);
                Span(item.Properties[typeof(Grid), "ColumnSpan"], lastColumn - column + 1);
                Span(item.Properties[typeof(Grid), "RowSpan"], lastRow - row + 1);
            }

            HorizontalAlignment h = Horizontal(item);
            VerticalAlignment v = Vertical(item);
            Thickness old = Place.SourceMarginOf(item);
            double left = request.Bounds.X - columns[column];
            double right = columns[lastColumn + 1] - request.Bounds.Right;
            double top = request.Bounds.Y - rows[row];
            double bottom = rows[lastRow + 1] - request.Bounds.Bottom;
            var margin = new Thickness(
                h == HorizontalAlignment.Right ? old.Left : left,
                v == VerticalAlignment.Bottom ? old.Top : top,
                h == HorizontalAlignment.Left ? old.Right : right,
                v == VerticalAlignment.Top ? old.Bottom : bottom);
            item.Properties["Margin"].SetValue(FormatMargin(margin));
            if ((item.Properties["Width"].IsSet || (request.IsResize && h != HorizontalAlignment.Stretch)) && Place.Changes(item, request.Bounds.Width, width: true))
            {
                item.Properties["Width"].SetValue(Place.Format(request.Bounds.Width));
            }

            if ((item.Properties["Height"].IsSet || (request.IsResize && v != VerticalAlignment.Stretch)) && Place.Changes(item, request.Bounds.Height, width: false))
            {
                item.Properties["Height"].SetValue(Place.Format(request.Bounds.Height));
            }

            return;
        }

        if (HasCells)
        {
            Cell(item.Properties[typeof(Grid), "Column"], column);
            Cell(item.Properties[typeof(Grid), "Row"], row);
        }

        item.Properties["Margin"].SetValue($"{Place.Format(request.Bounds.X - columns[column])},{Place.Format(request.Bounds.Y - rows[row])},0,0");
        bool wasStretched = false;
        string? hs = item.Properties["HorizontalAlignment"].SourceText;
        if (hs != "Left")
        {
            item.Properties["HorizontalAlignment"].SetValue("Left");
            wasStretched |= hs is null or "Stretch";
        }

        string? vs = item.Properties["VerticalAlignment"].SourceText;
        if (vs != "Top")
        {
            item.Properties["VerticalAlignment"].SetValue("Top");
            wasStretched |= vs is null or "Stretch";
        }

        Place.Size(request, force: wasStretched);
    }

    // Whether the element is already laid out in this panel (a move inside it), rather than new or coming from another.
    private static bool IsChildOf(ModelItem item, ModelItem panel) =>
        item.View?.PlatformObject is FrameworkElement element && panel.View?.PlatformObject is { } live && ReferenceEquals(element.Parent, live);

    internal static HorizontalAlignment Horizontal(ModelItem item) =>
        Enum.TryParse(item.Properties["HorizontalAlignment"].SourceText, ignoreCase: true, out HorizontalAlignment h) ? h
            : item.View?.PlatformObject is FrameworkElement e ? e.HorizontalAlignment : HorizontalAlignment.Stretch;

    internal static VerticalAlignment Vertical(ModelItem item) =>
        Enum.TryParse(item.Properties["VerticalAlignment"].SourceText, ignoreCase: true, out VerticalAlignment v) ? v
            : item.View?.PlatformObject is FrameworkElement e ? e.VerticalAlignment : VerticalAlignment.Stretch;

    internal static string FormatMargin(Thickness m) =>
        m.Left == m.Right && m.Top == m.Bottom && m.Left == m.Top ? Place.Format(m.Left)
            : $"{Place.Format(m.Left)},{Place.Format(m.Top)},{Place.Format(m.Right)},{Place.Format(m.Bottom)}";

    private static void Span(ModelProperty property, int value)
    {
        if (property.IsSet && property.ComputedValue is int current && current == Math.Max(1, value))
        {
            return; // unchanged, as written (an attribute or a property element)
        }

        if (value <= 1)
        {
            if (property.IsSet)
            {
                property.ClearValue();
            }
        }
        else if (property.SourceText != value.ToString(CultureInfo.InvariantCulture))
        {
            property.SetValue(value.ToString(CultureInfo.InvariantCulture));
        }
    }

    // Track edges of a live grid: the content origin plus the actual sizes of its definitions.
    private static (double[] Columns, double[] Rows) Tracks(Grid grid, Rect content)
    {
        static double[] Edges(double start, double end, IEnumerable<double> sizes)
        {
            var edges = new List<double> { start };
            foreach (double size in sizes)
            {
                edges.Add(edges[^1] + size);
            }

            if (edges.Count == 1)
            {
                edges.Add(end);
            }

            return [.. edges];
        }

        return (
            Edges(content.Left, content.Right, grid.ColumnDefinitions.Select(c => c.ActualWidth)),
            Edges(content.Top, content.Bottom, grid.RowDefinitions.Select(r => r.ActualHeight)));
    }

    // The track whose start is at or before the position (clamped to the tracks).
    private static int Track(double[] edges, double position)
    {
        int track = 0;
        for (int i = 0; i < edges.Length - 1; i++)
        {
            if (position >= edges[i] - 0.5)
            {
                track = i;
            }
        }

        return track;
    }

    private static void Cell(ModelProperty property, int value)
    {
        string text = value.ToString(CultureInfo.InvariantCulture);
        if (property.SourceText?.Trim() == text || (property.IsSet && property.ComputedValue is int current && current == value))
        {
            // Unchanged: an explicit Grid.Column="0" (or a <Grid.Row>0</Grid.Row> property element) stays as written.
            return;
        }

        if (value == 0)
        {
            if (property.IsSet)
            {
                property.ClearValue();
            }
        }
        else if (property.SourceText != text)
        {
            property.SetValue(text);
        }
    }
}

/// <summary>Single-child containers (Border, ContentControl, Viewbox): a grid of one cell inside the content box.</summary>
public sealed class ContentPlacementAdapter : GridPlacementAdapter
{
    /// <inheritdoc/>
    protected override bool HasCells => false;
}

/// <summary>Flow panels (StackPanel, WrapPanel, DockPanel, ...): the position comes from the order; only size changes.</summary>
public sealed class FlowPlacementAdapter : PlacementAdapter
{
    /// <inheritdoc/>
    public override bool IsFreeForm => false;

    /// <inheritdoc/>
    public override void SetPosition(ModelItem panel, PlacementRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.IsResize)
        {
            Place.Size(request, force: false);
        }
    }
}
