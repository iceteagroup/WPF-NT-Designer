// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Design;

/// <summary>
/// Rows and columns of a Grid, as the rails and the smart tag edit them: insert a track by splitting the one under a
/// position (star and pixel sizes keep their kind, in proportion), remove a track (its children move to the previous
/// one), resize a track to a pixel size. Children's <c>Grid.Row</c>/<c>Grid.Column</c> follow. Call inside an editing
/// scope.
/// </summary>
public static class GridTracks
{
    /// <summary>Inserts a track by splitting the track under a position (root coordinates, design units).</summary>
    /// <param name="grid">The Grid.</param>
    /// <param name="rows">Rows (true) or columns.</param>
    /// <param name="position">The split position, root coordinates.</param>
    /// <returns>The index of the new track.</returns>
    public static int Insert(ModelItem grid, bool rows, double position)
    {
        ArgumentNullException.ThrowIfNull(grid);
        (double start, double[] sizes) = Tracks(grid, rows);
        ModelItemCollection definitions = Definitions(grid, rows);
        double offset = position - start;
        if (definitions.Count == 0)
        {
            // One implicit track becomes two.
            double total = sizes[0];
            definitions.Add(NewDefinition(grid, rows, Star(offset)));
            definitions.Add(NewDefinition(grid, rows, Star(total - offset)));
            Shift(grid, rows, 0, 1, inTrack: (0, offset, total));
            return 1;
        }

        int index = 0;
        double edge = 0;
        while (index < sizes.Length - 1 && offset >= edge + sizes[index])
        {
            edge += sizes[index];
            index++;
        }

        double left = Math.Clamp(offset - edge, 1, Math.Max(1, sizes[index] - 1));
        double right = Math.Max(1, sizes[index] - left);
        ModelItem split = definitions[index];
        string? size = split.Properties[SizeName(rows)].SourceText;
        bool pixel = size is not null && double.TryParse(size, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        split.Properties[SizeName(rows)].SetValue(pixel ? Format(left) : Star(left));
        definitions.Insert(index + 1, NewDefinition(grid, rows, pixel ? Format(right) : Star(right)));
        Shift(grid, rows, index, 1, inTrack: (index, left, sizes[index]));
        return index + 1;
    }

    /// <summary>
    /// Inserts a new track before or after a track (Visual Studio's Insert Row/Column Before and After; Phase 16m). The new
    /// track gets the size the track has as written (none when it has none). Children from the new track's position on
    /// move one track on; a child spanning across that position spans the new track too. A Grid without definitions
    /// (one implicit track) gets two.
    /// </summary>
    /// <param name="grid">The Grid.</param>
    /// <param name="rows">Rows (true) or columns.</param>
    /// <param name="index">The track to insert next to.</param>
    /// <param name="after">After the track (true) or before it.</param>
    /// <returns>The index of the new track.</returns>
    public static int InsertAt(ModelItem grid, bool rows, int index, bool after)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ModelItemCollection definitions = Definitions(grid, rows);
        int count = Math.Max(1, definitions.Count);
        if (index < 0 || index >= count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), $"The Grid has {count} {(rows ? "rows" : "columns")}.");
        }

        int at = after ? index + 1 : index;
        if (definitions.Count == 0)
        {
            definitions.Add(NewDefinition(grid, rows, null));
            definitions.Add(NewDefinition(grid, rows, null));
        }
        else
        {
            definitions.Insert(at, NewDefinition(grid, rows, definitions[index].Properties[SizeName(rows)].SourceText));
        }

        foreach (ModelItem child in grid.Content.ToList())
        {
            ModelProperty cell = child.Properties[typeof(Grid), rows ? "Row" : "Column"];
            ModelProperty span = child.Properties[typeof(Grid), rows ? "RowSpan" : "ColumnSpan"];
            int start = Cell(cell);
            int length = Span(span);
            if (start >= at)
            {
                SetCell(cell, start + 1);
            }
            else if (start + length > at)
            {
                SetSpan(span, length + 1);
            }
        }

        return at;
    }

    /// <summary>
    /// Swaps a track with the one before (-1) or after (+1) it (Visual Studio's Move Row/Column Before and After; Phase
    /// 16m): the definitions trade places, attributes and all, and the children of the two tracks trade rows (or
    /// columns). Spans are kept; a child spanning both tracks stays where it is.
    /// </summary>
    /// <param name="grid">The Grid.</param>
    /// <param name="rows">Rows (true) or columns.</param>
    /// <param name="index">The track.</param>
    /// <param name="by">-1 (before) or +1 (after).</param>
    public static void Move(ModelItem grid, bool rows, int index, int by)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ModelItemCollection definitions = Definitions(grid, rows);
        int other = index + by;
        if (by is not (-1 or 1) || index < 0 || index >= definitions.Count || other < 0 || other >= definitions.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), $"Track {index} of {definitions.Count} {(rows ? "rows" : "columns")} cannot move {(by < 0 ? "before" : "after")}.");
        }

        int first = Math.Min(index, other);

        // Moving the second of the two before the first swaps them, the definition element and everything in it.
        definitions.Insert(first, definitions[first + 1]);
        foreach (ModelItem child in grid.Content.ToList())
        {
            ModelProperty cell = child.Properties[typeof(Grid), rows ? "Row" : "Column"];
            int value = Cell(cell);
            if (value == first && Span(child.Properties[typeof(Grid), rows ? "RowSpan" : "ColumnSpan"]) > 1)
            {
                // Spanning both tracks: still on the same two.
                continue;
            }

            if (value == first)
            {
                SetCell(cell, first + 1);
            }
            else if (value == first + 1)
            {
                SetCell(cell, first);
            }
        }
    }

    /// <summary>
    /// Removes a track (the rails' × and Visual Studio's Delete Row/Column): its children move to the previous track (or
    /// stay in the first), as Visual Studio does; a child spanning several tracks keeps its start and spans one track
    /// less. One track left is the same as none, so its definition goes too.
    /// </summary>
    /// <param name="grid">The Grid.</param>
    /// <param name="rows">Rows (true) or columns.</param>
    /// <param name="index">The track.</param>
    public static void Remove(ModelItem grid, bool rows, int index)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ModelItemCollection definitions = Definitions(grid, rows);
        if (index < 0 || index >= definitions.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), $"The Grid has {definitions.Count} {(rows ? "rows" : "columns")}.");
        }

        foreach (ModelItem child in grid.Content.ToList())
        {
            ModelProperty cell = child.Properties[typeof(Grid), rows ? "Row" : "Column"];
            ModelProperty span = child.Properties[typeof(Grid), rows ? "RowSpan" : "ColumnSpan"];
            int value = Cell(cell);
            int length = Span(span);
            if (length > 1 && value <= index && value + length > index)
            {
                // Spanning the removed track: one track less, from the same start.
                SetSpan(span, length - 1);
            }
            else if (value > index || (value == index && index > 0))
            {
                SetCell(cell, value - 1);
            }
        }

        definitions.Remove(definitions[index]);
        if (definitions.Count == 1)
        {
            // One track is the same as none.
            definitions.Remove(definitions[0]);
        }
    }

    /// <summary>
    /// Resizes a track. When it and the next track are both star tracks, the two are resized together and stay stars:
    /// their total weight and total size are kept, so the rest of the Grid does not move (Visual Studio's rails).
    /// Otherwise the track gets a size in pixels.
    /// </summary>
    /// <param name="grid">The Grid.</param>
    /// <param name="rows">Rows (true) or columns.</param>
    /// <param name="index">The track.</param>
    /// <param name="size">The new size, design units.</param>
    public static void Resize(ModelItem grid, bool rows, int index, double size)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ModelItemCollection definitions = Definitions(grid, rows);
        if (index < 0 || index >= definitions.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), $"The Grid has {definitions.Count} {(rows ? "rows" : "columns")}.");
        }

        ModelProperty property = definitions[index].Properties[SizeName(rows)];
        ModelProperty? next = index + 1 < definitions.Count ? definitions[index + 1].Properties[SizeName(rows)] : null;
        (_, double[] sizes) = Tracks(grid, rows);
        if (next is not null
            && StarWeight(property.SourceText) is double weight
            && StarWeight(next.SourceText) is double nextWeight
            && index + 1 < sizes.Length)
        {
            double pair = sizes[index] + sizes[index + 1];
            if (pair > 2)
            {
                double first = Math.Clamp(size, 1, pair - 1);
                double total = weight + nextWeight;
                property.SetValue(Weight(total * first / pair));
                next.SetValue(Weight(total * (pair - first) / pair));
                return;
            }
        }

        if (StarWeight(property.SourceText) is not null && index < sizes.Length)
        {
            // A star track stays a star track (Visual Studio's rails): the gridline moves by taking the space from
            // (or giving it to) the pixel track after it, and the star weight is set so the track gets the new size next
            // to the Grid's other star tracks.
            double delta = size - sizes[index];
            bool nextPixel = next is not null && index + 1 < sizes.Length && IsPixel(next.SourceText);
            double otherWeights = 0, otherLengths = 0;
            for (int i = 0; i < definitions.Count && i < sizes.Length; i++)
            {
                if (i != index && StarWeight(definitions[i].Properties[SizeName(rows)].SourceText) is double w)
                {
                    otherWeights += w;
                    otherLengths += sizes[i];
                }
            }

            if (nextPixel)
            {
                double nextSize = Math.Max(1, sizes[index + 1] - delta);
                next!.SetValue(Format(nextSize));
                delta = sizes[index + 1] - nextSize;
                if (otherWeights > 0 && otherLengths > 0)
                {
                    // The star space grows by what the pixel track gave; this track takes all of it.
                    double mine = Math.Max(1, sizes[index] + delta);
                    property.SetValue(Weight(mine * otherWeights / otherLengths));
                }

                return;
            }

            if (otherWeights > 0 && otherLengths > 0)
            {
                // No pixel track to take from: the star space is shared again with the other star tracks.
                double space = sizes[index] + otherLengths;
                double mine = Math.Clamp(size, 1, Math.Max(1, space - 1));
                property.SetValue(Weight(mine * otherWeights / Math.Max(1, space - mine)));
                return;
            }
        }

        property.SetValue(Format(Math.Max(1, size)));
    }

    // A size in pixels as written ("120", not "Auto" or a star).
    private static bool IsPixel(string? text) =>
        text is not null && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    /// <summary>
    /// Makes a track a pixel, star or Auto track, keeping its current size where it can (Visual Studio's rail menu): a
    /// pixel track gets its laid-out size; a star track gets the weight that gives it its current size next to the
    /// Grid's other star tracks (or <c>*</c> when there are none); Auto sizes it to its content.
    /// </summary>
    /// <param name="grid">The Grid.</param>
    /// <param name="rows">Rows (true) or columns.</param>
    /// <param name="index">The track.</param>
    /// <param name="kind">pixel, star or auto.</param>
    public static void SetSizeKind(ModelItem grid, bool rows, int index, string kind)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ModelItemCollection definitions = Definitions(grid, rows);
        if (index < 0 || index >= definitions.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), $"The Grid has {definitions.Count} {(rows ? "rows" : "columns")}.");
        }

        (_, double[] sizes) = Tracks(grid, rows);
        double actual = index < sizes.Length ? sizes[index] : 0;
        ModelProperty property = definitions[index].Properties[SizeName(rows)];
        switch (kind)
        {
            case "pixel":
                property.SetValue(Format(Math.Max(1, actual)));
                break;
            case "auto":
                property.SetValue("Auto");
                break;
            case "star":
            {
                // Weight per unit of size of the other star tracks.
                double weights = 0, lengths = 0;
                for (int i = 0; i < definitions.Count && i < sizes.Length; i++)
                {
                    if (i != index && StarWeight(definitions[i].Properties[SizeName(rows)].SourceText) is double w)
                    {
                        weights += w;
                        lengths += sizes[i];
                    }
                }

                property.SetValue(weights > 0 && lengths > 0 && actual > 0 ? Weight(actual * weights / lengths) : "*");
                break;
            }

            default:
                throw new ArgumentException($"'{kind}' is not a track size kind (pixel, star or auto).", nameof(kind));
        }
    }

    // The weight of a star size ("*" or unset is 1, "2.5*" is 2.5), or null for pixel and Auto sizes.
    private static double? StarWeight(string? text)
    {
        string t = (text ?? "*").Trim();
        if (!t.EndsWith('*'))
        {
            return null;
        }

        return t.Length == 1 ? 1 : double.TryParse(t[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ? w : null;
    }

    // A star weight as written: "*" for 1, otherwise up to two decimals ("2*", "0.75*").
    private static string Weight(double weight)
    {
        double rounded = Math.Max(0.01, Math.Round(weight, 2));
        return rounded == 1 ? "*" : rounded.ToString("0.##", CultureInfo.InvariantCulture) + "*";
    }

    /// <summary>The grid's first edge and its track sizes, from the live grid (one track when it has no definitions).</summary>
    private static (double Start, double[] Sizes) Tracks(ModelItem grid, bool rows)
    {
        Rect bounds = grid.View?.Bounds ?? default;
        if (grid.View?.PlatformObject is not Grid live)
        {
            return (rows ? bounds.Top : bounds.Left, [rows ? bounds.Height : bounds.Width]);
        }

        double[] sizes = rows ? [.. live.RowDefinitions.Select(r => r.ActualHeight)] : [.. live.ColumnDefinitions.Select(c => c.ActualWidth)];
        return (rows ? bounds.Top : bounds.Left, sizes.Length == 0 ? [rows ? bounds.Height : bounds.Width] : sizes);
    }

    private static ModelItemCollection Definitions(ModelItem grid, bool rows) => grid.Properties[rows ? "RowDefinitions" : "ColumnDefinitions"].Collection;

    private static ModelItem NewDefinition(ModelItem grid, bool rows, string? size)
    {
        ModelItem definition = ModelFactory.CreateItem(grid.Context, rows ? typeof(RowDefinition) : typeof(ColumnDefinition));
        if (size is not null)
        {
            definition.Properties[SizeName(rows)].SetValue(size);
        }

        return definition;
    }

    // Children after the split track move one on; children in the split track whose start is past the split move too.
    // A child that straddles the split (starts before it and ends after it) spans the new track too, so it keeps its
    // place and size. Nothing jumps (Visual Studio's rails): a child that moves into the new track has its margin rebased
    // to that track's start, and a child that stays before the split and is placed from the track's far side has that
    // margin rebased to the split.
    private static void Shift(ModelItem grid, bool rows, int index, int by, (int Track, double Split, double Size) inTrack)
    {
        double split = inTrack.Split + Offset(grid, rows, inTrack.Track);
        foreach (ModelItem child in grid.Content.ToList())
        {
            ModelProperty cell = child.Properties[typeof(Grid), rows ? "Row" : "Column"];
            ModelProperty span = child.Properties[typeof(Grid), rows ? "RowSpan" : "ColumnSpan"];
            int value = Cell(cell);
            int length = Span(span);
            if (value > index)
            {
                SetCell(cell, value + by);
                continue;
            }

            if (value + length - 1 < inTrack.Track)
            {
                // Ends before the split track.
                continue;
            }

            (double start, double end)? extent = child.View is { } view && grid.View is { } g
                ? rows ? (view.Bounds.Top - g.Bounds.Top, view.Bounds.Bottom - g.Bounds.Top) : (view.Bounds.Left - g.Bounds.Left, view.Bounds.Right - g.Bounds.Left)
                : null;
            if (value == inTrack.Track && extent is { } e && e.start >= split)
            {
                SetCell(cell, value + by);
                Rebase(child, rows, near: inTrack.Split, far: 0);
            }
            else if (extent is { } x ? x.end > split : value < inTrack.Track)
            {
                SetSpan(span, length + by);
            }
            else if (value + length - 1 == inTrack.Track)
            {
                // Stays before the split, in a cell that now ends at the split.
                Rebase(child, rows, near: 0, far: inTrack.Size - inTrack.Split);
            }
        }
    }

    // Takes a cell's moved edges off the margin sides the child's alignment measures from (a written margin only).
    private static void Rebase(ModelItem child, bool rows, double near, double far)
    {
        ModelProperty property = child.Properties["Margin"];
        string? text = property.SourceText;
        if (string.IsNullOrWhiteSpace(text) || text.TrimStart().StartsWith('{'))
        {
            return;
        }

        bool fromNear, fromFar;
        if (rows)
        {
            VerticalAlignment v = GridPlacementAdapter.Vertical(child);
            (fromNear, fromFar) = (v is VerticalAlignment.Top or VerticalAlignment.Stretch, v is VerticalAlignment.Bottom or VerticalAlignment.Stretch);
        }
        else
        {
            HorizontalAlignment h = GridPlacementAdapter.Horizontal(child);
            (fromNear, fromFar) = (h is HorizontalAlignment.Left or HorizontalAlignment.Stretch, h is HorizontalAlignment.Right or HorizontalAlignment.Stretch);
        }

        double n = fromNear ? near : 0, f = fromFar ? far : 0;
        if (n == 0 && f == 0)
        {
            return;
        }

        Thickness m = Place.SourceMarginOf(child);
        m = rows ? new Thickness(m.Left, m.Top - n, m.Right, m.Bottom - f) : new Thickness(m.Left - n, m.Top, m.Right - f, m.Bottom);
        property.SetValue(GridPlacementAdapter.FormatMargin(m));
    }

    private static double Offset(ModelItem grid, bool rows, int track)
    {
        (_, double[] sizes) = Tracks(grid, rows);
        return sizes.Take(track).Sum();
    }

    private static int Cell(ModelProperty cell) =>
        int.TryParse(cell.SourceText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;

    private static int Span(ModelProperty span) =>
        int.TryParse(span.SourceText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? Math.Max(1, value) : 1;

    private static void SetSpan(ModelProperty span, int value)
    {
        if (value <= 1)
        {
            if (span.IsSet)
            {
                span.ClearValue();
            }
        }
        else
        {
            span.SetValue(value.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static void SetCell(ModelProperty cell, int value)
    {
        if (value <= 0)
        {
            if (cell.IsSet)
            {
                cell.ClearValue();
            }
        }
        else
        {
            cell.SetValue(value.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static string SizeName(bool rows) => rows ? "Height" : "Width";

    private static string Star(double size) => Format(size) + "*";

    private static string Format(double value) => (Math.Round(value) + 0d).ToString("0", CultureInfo.InvariantCulture); // + 0d: -0 is written 0
}

/// <summary>Smart-tag actions of a Grid: add or remove its last row and column.</summary>
public sealed class GridActions : ActionProvider
{
    /// <inheritdoc/>
    public override IEnumerable<DesignerAction> GetActions(ModelItem item)
    {
        yield return new DesignerActionHeader("Grid");
        yield return new DesignerActionMethod("Add row", g => AddLast(g, rows: true));
        yield return new DesignerActionMethod("Add column", g => AddLast(g, rows: false));
        yield return new DesignerActionMethod("Remove last row", g => RemoveLast(g, rows: true));
        yield return new DesignerActionMethod("Remove last column", g => RemoveLast(g, rows: false));
    }

    // Splits the last track in half.
    private static void AddLast(ModelItem grid, bool rows)
    {
        Rect bounds = grid.View?.Bounds ?? default;
        double end = rows ? bounds.Bottom : bounds.Right;
        double lastStart = rows ? bounds.Top : bounds.Left;
        if (grid.View?.PlatformObject is Grid live)
        {
            double[] sizes = rows ? [.. live.RowDefinitions.Select(r => r.ActualHeight)] : [.. live.ColumnDefinitions.Select(c => c.ActualWidth)];
            lastStart += sizes.Length > 1 ? sizes.Take(sizes.Length - 1).Sum() : 0;
        }

        GridTracks.Insert(grid, rows, (lastStart + end) / 2);
    }

    private static void RemoveLast(ModelItem grid, bool rows)
    {
        int count = grid.Properties[rows ? "RowDefinitions" : "ColumnDefinitions"].Collection.Count;
        if (count > 0)
        {
            GridTracks.Remove(grid, rows, count - 1);
        }
    }
}
