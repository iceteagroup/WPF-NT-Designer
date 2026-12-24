// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// Reads the laid-out geometry of every element of a loaded document from the live tree, in design units relative
/// to the root, keyed by the element's index in the document. The server computes glyphs, hit tests, snaplines and
/// placements from this snapshot (the server owns the decisions; the host only measures). Call on the UI thread.
/// </summary>
internal static class LayoutCapture
{
    public static HostElementLayout[] Capture(LoadResult load, FrameworkElement root, HostDesign? design = null)
    {
        // Elements on the surface: mapped objects that are visuals inside the root (resources, brushes and
        // definitions have no box of their own).
        var byIndex = new Dictionary<int, FrameworkElement>();
        foreach ((object instance, XamlElement element) in load.Nodes)
        {
            if (instance is FrameworkElement fe && (fe == root || root.IsAncestorOf(fe)) && !byIndex.ContainsKey(element.Index) && !InCollapsedPart(fe, root, load))
            {
                byIndex[element.Index] = fe;
            }
        }

        // The parts of the template being edited (Phase 15g): their parent is the enclosing part, or the control.
        IReadOnlyDictionary<int, FrameworkElement> parts = design?.TemplateParts ?? new Dictionary<int, FrameworkElement>();
        int scope = design?.TemplateScope ?? -1;
        var partParents = new Dictionary<int, int>();
        int preview = -1;
        if (design?.TemplatePreview is { } shown && scope >= 0 && !byIndex.ContainsKey(scope))
        {
            // A template previewed in a resource dictionary or App.xaml (Phase 15h): the preview stands for the
            // ControlTemplate element, under the document's root.
            byIndex[scope] = shown;
            preview = scope;
        }

        foreach ((int index, FrameworkElement part) in parts)
        {
            if (byIndex.ContainsKey(index) || index >= design!.Model.Document.Elements.Count)
            {
                continue;
            }

            int parent = scope;
            for (XamlElement? p = design.Model.Document.Elements[index].Parent; p is not null; p = p.Parent)
            {
                if (parts.ContainsKey(p.Index))
                {
                    parent = p.Index;
                    break;
                }
            }

            byIndex[index] = part;
            partParents[index] = parent;
        }

        // The elements shown in open menus (Phase 16q): their parents are their XAML ancestors (the owner, the menu item).
        var inMenu = new HashSet<int>();
        foreach ((int index, FrameworkElement opened) in design?.MenuParts ?? new Dictionary<int, FrameworkElement>())
        {
            if (byIndex.TryAdd(index, opened))
            {
                inMenu.Add(index);
            }
        }

        // Inherited elements (visual inheritance): where they are in the live tree, not in the document, is their place.
        bool inherits = design?.LoadedDocument.Inherited.Count > 0;
        var liveIndexes = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        if (inherits)
        {
            foreach ((int index, FrameworkElement element) in byIndex)
            {
                liveIndexes[element] = index;
            }
        }

        Dictionary<int, int>? order = inherits ? DrawingOrder(root, liveIndexes) : null;
        var result = new List<HostElementLayout>(byIndex.Count);
        foreach ((int index, FrameworkElement element) in byIndex.OrderBy(p => p.Key))
        {
            int parent = -1;
            if (partParents.TryGetValue(index, out int partParent))
            {
                parent = partParent;
            }
            else if (index == preview)
            {
                parent = load.Nodes.TryGetValue(root, out XamlElement? rootElement) ? rootElement.Index : 0;
            }
            else
            {
                XamlElement node = load.Nodes[element];
                bool inherited = inherits && design!.LoadedDocument.InheritedBy(node) is not null;
                if (inherited)
                {
                    parent = LiveParent(element, liveIndexes) ?? 0;
                }

                for (XamlElement? p = inherited ? null : node.Parent; p is not null; p = p.Parent)
                {
                    if (byIndex.ContainsKey(p.Index) && !partParents.ContainsKey(p.Index))
                    {
                        parent = p.Index;
                        break;
                    }
                }
            }

            Rect bounds = design?.BoundsOf(element) ?? BoundsIn(element, root);
            bool menu = inMenu.Contains(index);
            // Containers are what the parent and placement adapters say (Phase 6); the kind names the common cases.
            (bool isContainer, bool accepts, bool freeForm) = design?.ContainerInfo(index) ?? default;
            HostContainerKind container = !isContainer ? HostContainerKind.None : !freeForm ? HostContainerKind.Panel : element switch
            {
                Grid => HostContainerKind.Grid,
                Decorator or ContentControl => HostContainerKind.Content,
                _ => HostContainerKind.Canvas,
            };

            double[]? columns = null;
            double[]? rows = null;
            if (element is Grid grid && !menu)
            {
                Point origin = element.TranslatePoint(new Point(0, 0), root);
                columns = Edges(grid.ColumnDefinitions.Select(c => c.ActualWidth), origin.X, grid.ActualWidth);
                rows = Edges(grid.RowDefinitions.Select(r => r.ActualHeight), origin.Y, grid.ActualHeight);
            }

            // A snap line provider's baseline replaces the measured one.
            HostSnapLine[]? snapLines = design?.SnapLines(index);
            bool unscaled = Math.Abs(bounds.Width - element.ActualWidth) < 0.5 && Math.Abs(bounds.Height - element.ActualHeight) < 0.5;
            result.Add(new HostElementLayout
            {
                Index = index,
                ParentIndex = parent,
                Order = order?.GetValueOrDefault(index, index),
                TypeName = element.GetType().Name,
                X = bounds.X,
                Y = bounds.Y,
                Width = bounds.Width,
                Height = bounds.Height,
                Margin = [element.Margin.Left, element.Margin.Top, element.Margin.Right, element.Margin.Bottom],
                Baseline = snapLines?.FirstOrDefault(l => l.Type == "baseline")?.Offset ?? Baseline(element),
                SnapLines = snapLines,
                Container = container,
                Columns = columns,
                Rows = rows,
                ContentBox = container == HostContainerKind.None ? null : ContentBox(element, bounds),
                AcceptsChildren = accepts,
                AcceptsInlines = design?.AcceptsInlines(index) == true,
                FreeForm = freeForm,
                IsTabStop = element is Control { IsTabStop: true, Focusable: true },
                HasActions = design?.HasActions(index) == true,
                IsControl = element is Control,
                IsScrollViewer = element is ScrollViewer,
                Cell = menu || (inherits && design!.LoadedDocument.InheritedBy(load.Nodes.GetValueOrDefault(element, load.Nodes[root])) is not null) ? null : CellOf(element, root),
                HorizontalAlignment = element.HorizontalAlignment.ToString(),
                VerticalAlignment = element.VerticalAlignment.ToString(),
                TemplateOf = partParents.ContainsKey(index) ? scope : null,
                AdditionalTemplates = design?.AdditionalTemplates(index),
                // Size limits (Phase 16l) are in the element's own units: reported only when it is drawn unscaled (not in
                // a Viewbox or under a scale transform), where they are root units too.
                MinWidth = unscaled && element.MinWidth > 0 && double.IsFinite(element.MinWidth) ? element.MinWidth : null,
                MinHeight = unscaled && element.MinHeight > 0 && double.IsFinite(element.MinHeight) ? element.MinHeight : null,
                MaxWidth = unscaled && double.IsFinite(element.MaxWidth) ? element.MaxWidth : null,
                MaxHeight = unscaled && double.IsFinite(element.MaxHeight) ? element.MaxHeight : null,
                DefaultEvent = design?.DefaultEvent(index),
                IsPanel = element is Panel,
                ShowsDesignBorder = !menu && HasNoBorder(element),
                InMenu = menu,
            });
        }

        return [.. result];
    }

    /// <summary>The index of the nearest element around one that the document has, or null.</summary>
    internal static int? LiveParent(FrameworkElement element, IReadOnlyDictionary<object, int> indexes)
    {
        for (DependencyObject? e = element; e is not null;)
        {
            e = (e is Visual ? VisualTreeHelper.GetParent(e) : null) ?? LogicalTreeHelper.GetParent(e);
            if (e is not null && indexes.TryGetValue(e, out int index))
            {
                return index;
            }
        }

        return null;
    }

    private static Dictionary<int, int> DrawingOrder(FrameworkElement root, Dictionary<object, int> indexes)
    {
        var order = new Dictionary<int, int>();
        void Visit(DependencyObject element)
        {
            if (indexes.TryGetValue(element, out int index))
            {
                order.TryAdd(index, order.Count);
            }

            int count = VisualTreeHelper.GetChildrenCount(element);
            for (int i = 0; i < count; i++)
            {
                Visit(VisualTreeHelper.GetChild(element, i));
            }
        }

        Visit(root);
        return order;
    }

    // A container that draws no border of its own: a Panel (Grid, StackPanel, Canvas ...), a Border without a visible
    // one (no brush, or a zero thickness), and an empty modern control that draws nothing of its extent (IsEmptyModern). The designer outlines it, as Visual Studio does a borderless Panel.
    internal static bool HasNoBorder(FrameworkElement element) => element switch
    {
        Panel => true,
        Border border => border.BorderBrush is null || border.BorderThickness is { Left: 0, Top: 0, Right: 0, Bottom: 0 },
        _ => IsEmptyModern(element),
    };

    // The modern controls that draw nothing of their extent while they are empty, by type (a derived one too), with
    // what they show: the collections, arrays or sources that are all empty or unset while they are.
    private static readonly Dictionary<string, string[]> EmptyModern = new(StringComparer.Ordinal)
    {
        ["System.Windows.Controls.ActionCardList"] = ["DataSource"],
        ["System.Windows.Controls.ActivityTimeline"] = ["Items", "DataSource"],
        ["System.Windows.Controls.AvatarGroup"] = ["Items"],
        ["System.Windows.Controls.ChartView"] = ["Series", "DataSource"],
        ["System.Windows.Controls.KanbanBoard"] = ["Columns", "DataSource"],
        ["System.Windows.Controls.OrgChart"] = ["Nodes"],
        ["System.Windows.Controls.SegmentedButton"] = ["Items"],
        ["System.Windows.Controls.Sparkline"] = ["Values"],
        ["System.Windows.Controls.Stepper"] = ["Steps"],
    };

    // Whether an element is one of those modern controls, and empty: the designer outlines it until it shows something.
    internal static bool IsEmptyModern(object element)
    {
        for (Type? type = element.GetType(); type is not null; type = type.BaseType)
        {
            if (type.FullName is not { } name || !EmptyModern.TryGetValue(name, out string[]? shown))
            {
                continue;
            }

            foreach (string property in shown)
            {
                System.Reflection.PropertyInfo? info = null;
                for (Type? t = element.GetType(); t is not null && info is null; t = t.BaseType)
                {
                    info = t.GetProperty(property, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
                }

                object? value = info?.GetIndexParameters().Length == 0 ? info.GetValue(element) : null;
                bool empty = value switch
                {
                    null => true,
                    string text => text.Length == 0,
                    System.Collections.ICollection collection => collection.Count == 0,
                    System.Collections.IEnumerable sequence => !sequence.GetEnumerator().MoveNext(),
                    _ => false,
                };
                if (!empty)
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    // The rectangle an element is aligned in: its Grid cell (with spans), or the content box of a single-child
    // container; null on Canvas and in flow panels, where alignment pins do not apply.
    internal static double[]? CellOf(FrameworkElement element, FrameworkElement root)
    {
        if (element == root)
        {
            return null;
        }

        if (VisualTreeHelper.GetParent(element) is Grid grid)
        {
            Rect g = BoundsIn(grid, root);
            int column = Grid.GetColumn(element), row = Grid.GetRow(element);
            double[] xs = Edges(grid.ColumnDefinitions.Select(c => c.ActualWidth), g.X, g.Width);
            double[] ys = Edges(grid.RowDefinitions.Select(r => r.ActualHeight), g.Y, g.Height);
            int c0 = Math.Clamp(column, 0, xs.Length - 2), c1 = Math.Clamp(column + Grid.GetColumnSpan(element), c0 + 1, xs.Length - 1);
            int r0 = Math.Clamp(row, 0, ys.Length - 2), r1 = Math.Clamp(row + Grid.GetRowSpan(element), r0 + 1, ys.Length - 1);
            return [xs[c0], ys[r0], xs[c1] - xs[c0], ys[r1] - ys[r0]];
        }

        FrameworkElement? container = element.Parent as FrameworkElement;
        if (container is Decorator or ContentControl && container != null)
        {
            return ContentBox(container, BoundsIn(container, root));
        }

        return null;
    }

    // Whether an element sits in a part of a control's template that is collapsed (a closed Expander's content): a fresh
    // load never puts such content in the visual tree, but content closed in place (an edit applied to the live tree,
    // D-078) stays there with its last layout. Elements of the document collapsed by their own Visibility are left
    // as they are (the designer's Visibility shadow decides).
    private static bool InCollapsedPart(FrameworkElement element, FrameworkElement root, LoadResult load)
    {
        for (DependencyObject? e = System.Windows.Media.VisualTreeHelper.GetParent(element); e is not null && e != root; e = System.Windows.Media.VisualTreeHelper.GetParent(e))
        {
            if (e is UIElement { Visibility: Visibility.Collapsed } && !load.Nodes.ContainsKey(e))
            {
                return true;
            }
        }

        return false;
    }

    internal static Rect BoundsIn(FrameworkElement element, FrameworkElement root)
    {
        if (element == root)
        {
            return new Rect(0, 0, element.ActualWidth, element.ActualHeight);
        }

        try
        {
            return element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty;
        }
    }

    // Edges of consecutive tracks starting at origin; a Grid without definitions has one track.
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

    internal static Rect ContentBounds(FrameworkElement element, Rect bounds)
    {
        double[] box = ContentBox(element, bounds);
        return new Rect(box[0], box[1], box[2], box[3]);
    }

    private static double[] ContentBox(FrameworkElement element, Rect bounds)
    {
        Thickness inset = element switch
        {
            Border b => Add(b.BorderThickness, b.Padding),
            Control c => Add(c.BorderThickness, c.Padding),
            _ => default,
        };
        return [bounds.X + inset.Left, bounds.Y + inset.Top, Math.Max(0, bounds.Width - inset.Left - inset.Right), Math.Max(0, bounds.Height - inset.Top - inset.Bottom)];
    }

    private static Thickness Add(Thickness a, Thickness b) => new(a.Left + b.Left, a.Top + b.Top, a.Right + b.Right, a.Bottom + b.Bottom);

    // The baseline of the first line of text the element shows (its own or its first TextBlock's). A TextBox draws its
    // text without a TextBlock: its first character's rectangle gives the line's top (Phase 16b).
    internal static double? Baseline(FrameworkElement element)
    {
        if (element is TextBox box)
        {
            Rect first = box.ActualHeight > 0 ? box.GetRectFromCharacterIndex(0) : Rect.Empty;
            return first.IsEmpty || !double.IsFinite(first.Top) ? null : first.Top + box.FontFamily.Baseline * box.FontSize;
        }

        TextBlock? text = element as TextBlock ?? FirstTextBlock(element);
        if (text is null || text.ActualHeight <= 0)
        {
            return null;
        }

        double top = text == element ? 0 : text.TranslatePoint(new Point(0, 0), element).Y;
        double ascent = text.FontFamily.Baseline * text.FontSize;
        return top + text.Padding.Top + ascent;
    }

    private static TextBlock? FirstTextBlock(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBlock { ActualHeight: > 0 } text)
            {
                return text;
            }

            if (FirstTextBlock(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }
}
