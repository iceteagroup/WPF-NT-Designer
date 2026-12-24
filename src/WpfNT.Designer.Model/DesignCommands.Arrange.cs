// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Model;

/// <summary>
/// The surface's context menu commands (Phase 15a): Order, Align, Make Same Size,
/// Layout reset, Group Into and Ungroup. Each is one editing scope and goes through the placement and parent adapters
/// like a drag, so every container writes its own layout properties.
/// </summary>
public sealed partial class DesignCommands
{
    /// <summary>The containers offered by Group Into, in Visual Studio's order.</summary>
    public static readonly IReadOnlyList<Type> GroupContainers =
    [
        typeof(Border), typeof(Canvas), typeof(DockPanel), typeof(Grid), typeof(ScrollViewer), typeof(StackPanel),
        typeof(UniformGrid), typeof(Viewbox), typeof(WrapPanel),
    ];

    /// <summary>
    /// Changes the drawing order of elements among their siblings by moving them in the source: <c>front</c> (last
    /// child), <c>forward</c> (one place later), <c>backward</c> (one place earlier) or <c>back</c> (first child).
    /// </summary>
    /// <param name="indexes">The elements; they must share a parent.</param>
    /// <param name="how">front, forward, backward or back.</param>
    /// <returns>The result, with the elements selected.</returns>
    public CommandResult Order(IReadOnlyList<int> indexes, string how)
    {
        (XamlModelItem[] items, ModelItem parent) = Siblings(indexes, "Order");
        string description = how switch
        {
            "front" => "Bring to front",
            "forward" => "Bring forward",
            "backward" => "Send backward",
            "back" => "Send to back",
            _ => throw new ArgumentException($"'{how}' is not an order command.", nameof(how)),
        };

        // In document order; Insert takes the position the element gets once it is out of the list.
        XamlModelItem[] ordered = [.. items.OrderBy(i => parent.Content.IndexOf(i))];
        return Run(description, items, () =>
        {
            switch (how)
            {
                case "front":
                    foreach (XamlModelItem item in ordered)
                    {
                        parent.Content.Insert(parent.Content.Count - 1, item);
                    }

                    break;
                case "back":
                    foreach (XamlModelItem item in ordered.Reverse())
                    {
                        parent.Content.Insert(0, item);
                    }

                    break;
                case "forward":
                    foreach (XamlModelItem item in ordered.Reverse())
                    {
                        int at = parent.Content.IndexOf(item);
                        if (at < parent.Content.Count - 1 && !items.Contains(parent.Content[at + 1]))
                        {
                            parent.Content.Insert(at + 1, item);
                        }
                    }

                    break;
                default:
                    foreach (XamlModelItem item in ordered)
                    {
                        int at = parent.Content.IndexOf(item);
                        if (at > 0 && !items.Contains(parent.Content[at - 1]))
                        {
                            parent.Content.Insert(at - 1, item);
                        }
                    }

                    break;
            }
        });
    }

    /// <summary>
    /// Aligns elements to the first one (the primary selection): <c>left</c>, <c>center</c>, <c>right</c>, <c>top</c>,
    /// <c>middle</c> or <c>bottom</c>. Elements in flow panels, which place their children themselves, are left alone.
    /// </summary>
    /// <param name="indexes">The elements, the primary one first.</param>
    /// <param name="edge">The edge or centre line.</param>
    /// <returns>The result, with the elements selected.</returns>
    public CommandResult Align(IReadOnlyList<int> indexes, string edge)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        if (indexes.Count < 2)
        {
            throw new InvalidOperationException("Select two or more elements to align them.");
        }

        Rect primary = BoundsOf(model.ItemAt(indexes[0]));
        var moves = new List<Placement>();
        foreach (int index in indexes.Skip(1))
        {
            XamlModelItem item = model.ItemAt(index);
            if (item.Parent is not { } parent || !IsFreeForm(parent))
            {
                continue;
            }

            Rect b = BoundsOf(item);
            double x = edge switch
            {
                "left" => primary.Left,
                "center" => primary.Left + ((primary.Width - b.Width) / 2),
                "right" => primary.Right - b.Width,
                _ => b.X,
            };
            double y = edge switch
            {
                "top" => primary.Top,
                "middle" => primary.Top + ((primary.Height - b.Height) / 2),
                "bottom" => primary.Bottom - b.Height,
                _ => b.Y,
            };
            if (edge is not ("left" or "center" or "right" or "top" or "middle" or "bottom"))
            {
                throw new ArgumentException($"'{edge}' is not an alignment.", nameof(edge));
            }

            if (Math.Abs(x - b.X) > 0.5 || Math.Abs(y - b.Y) > 0.5)
            {
                moves.Add(new Placement(index, new Rect(Math.Round(x), Math.Round(y), b.Width, b.Height)));
            }
        }

        return moves.Count == 0 ? new CommandResult(null, [.. indexes]) : Move(moves, null) with { Selection = [.. indexes] };
    }

    /// <summary>Gives elements the width, the height or both of the first one (the primary selection).</summary>
    /// <param name="indexes">The elements, the primary one first.</param>
    /// <param name="dimension">width, height or both.</param>
    /// <returns>The result, with the elements selected.</returns>
    public CommandResult MakeSameSize(IReadOnlyList<int> indexes, string dimension)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        if (indexes.Count < 2)
        {
            throw new InvalidOperationException("Select two or more elements to make them the same size.");
        }

        if (dimension is not ("width" or "height" or "both"))
        {
            throw new ArgumentException($"'{dimension}' is not a dimension.", nameof(dimension));
        }

        Rect primary = BoundsOf(model.ItemAt(indexes[0]));
        Placement[] moves = [.. indexes.Skip(1).Select(index =>
        {
            Rect b = BoundsOf(model.ItemAt(index));
            return new Placement(index, new Rect(
                b.X,
                b.Y,
                dimension is "width" or "both" ? primary.Width : b.Width,
                dimension is "height" or "both" ? primary.Height : b.Height));
        })];
        return Resize(moves) with { Selection = [.. indexes] };
    }

    /// <summary>
    /// Removes layout properties from the source (Visual Studio's Layout &gt; Reset): <c>margin</c>, <c>alignment</c>
    /// (horizontal and vertical), <c>size</c> (Width and Height) or <c>all</c> (those and the parent's layout properties,
    /// such as <c>Grid.Row</c> or <c>Canvas.Left</c>).
    /// </summary>
    /// <param name="indexes">The elements.</param>
    /// <param name="what">margin, alignment, size or all.</param>
    /// <returns>The result, with the elements selected.</returns>
    public CommandResult ResetLayout(IReadOnlyList<int> indexes, string what)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        string[] own = what switch
        {
            "margin" => ["Margin"],
            "alignment" => ["HorizontalAlignment", "VerticalAlignment"],
            "size" => ["Width", "Height"],
            "all" => ["Margin", "HorizontalAlignment", "VerticalAlignment", "Width", "Height"],
            _ => throw new ArgumentException($"'{what}' is not a layout reset.", nameof(what)),
        };
        XamlModelItem[] items = [.. indexes.Select(model.ItemAt)];
        return Run(what == "all" ? "Reset layout" : $"Reset {what}", items, () =>
        {
            foreach (XamlModelItem item in items)
            {
                foreach (string name in own)
                {
                    Clear(item.Properties[name]);
                }

                if (what == "all" && item.Parent is { } parent)
                {
                    foreach (PropertyIdentifier owned in Isolated<PlacementAdapter, PropertyIdentifier[]>(parent, a => [.. a.GetAttachedProperties(parent)], () => []))
                    {
                        Clear(item.Properties.Find(owned));
                    }
                }
            }
        });
    }

    /// <summary>
    /// Moves elements of flow panels (StackPanel, WrapPanel, DockPanel) with the arrow keys, as Visual Studio does: their
    /// Margin's left and top change. A Margin that is not a plain value (a binding, a resource) stays.
    /// </summary>
    /// <param name="indexes">The elements.</param>
    /// <param name="dx">The change of the left margin.</param>
    /// <param name="dy">The change of the top margin.</param>
    /// <returns>The result.</returns>
    public CommandResult NudgeMargin(IReadOnlyList<int> indexes, double dx, double dy)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        XamlModelItem[] items = [.. indexes.Select(model.ItemAt)];
        return Run("Move", items, () =>
        {
            foreach (XamlModelItem item in items)
            {
                ModelProperty margin = item.Properties["Margin"];
                // The base class may give an inherited element a margin.
                string unset = item is { Inherited: not null, View.PlatformObject: System.Windows.FrameworkElement { Margin: var m0 } }
                    ? string.Create(CultureInfo.InvariantCulture, $"{m0.Left},{m0.Top},{m0.Right},{m0.Bottom}")
                    : "0";
                if (ParseMargin(margin.IsSet ? margin.SourceText : unset) is not { } m)
                {
                    continue;
                }

                margin.SetValue(string.Join(',', new[] { m[0] + dx, m[1] + dy, m[2], m[3] }.Select(v => v.ToString(CultureInfo.InvariantCulture))));
            }
        });
    }

    private static double[]? ParseMargin(string? text)
    {
        string[] parts = (text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries);
        var values = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
            {
                return null;
            }
        }

        return values.Length switch
        {
            1 => [values[0], values[0], values[0], values[0]],
            2 => [values[0], values[1], values[0], values[1]],
            4 => values,
            _ => null,
        };
    }

    /// <summary>
    /// Puts elements of one parent into a new container where they are (Visual Studio's Group Into): the container takes
    /// the elements' place and the union of their bounds, and each element keeps its place on the surface. A
    /// single-child container (Border, ScrollViewer, Viewbox) takes one element.
    /// </summary>
    /// <param name="indexes">The elements; they must share a parent.</param>
    /// <param name="containerType">The container's type.</param>
    /// <returns>The result, with the new container selected.</returns>
    public CommandResult Group(IReadOnlyList<int> indexes, Type containerType)
    {
        ArgumentNullException.ThrowIfNull(containerType);
        (XamlModelItem[] items, ModelItem parent) = Siblings(indexes, "Group Into");
        if (items.Length > 1 && !typeof(Panel).IsAssignableFrom(containerType))
        {
            throw new InvalidOperationException($"A {containerType.Name} holds one element; select one element, or choose a panel.");
        }

        if (!CanParent(parent, containerType))
        {
            throw new InvalidOperationException($"{parent.ItemType.Name} cannot take a {containerType.Name}.");
        }

        XamlModelItem[] ordered = [.. items.OrderBy(i => parent.Content.IndexOf(i))];
        Rect[] boxes = [.. ordered.Select(BoundsOf)];
        Rect union = boxes.Aggregate(Rect.Union);
        bool parentFree = IsFreeForm(parent);
        XamlModelItem? container = null;
        CommandResult result = Run($"Group into {containerType.Name}", [], () =>
        {
            var created = (XamlModelItem)model.CreateItem(containerType, CreateOptions.None);
            int at = parent.Content.IndexOf(ordered[0]);
            Isolated<ParentAdapter, bool>(parent, a =>
            {
                a.Parent(parent, created, at);
                return true;
            }, () =>
            {
                parent.Content.Insert(at, created);
                return true;
            });
            if (parentFree)
            {
                SetPosition(parent, new PlacementRequest(created, union, isResize: true));
            }

            bool innerFree = IsFreeForm(created);
            bool innerMargins = innerFree && !PlacesOnCanvas(created);
            for (int i = 0; i < ordered.Length; i++)
            {
                XamlModelItem item = ordered[i];
                Natural natural = NaturalSize(parent, item);
                if (innerMargins && !PlacesOnCanvas(parent))
                {
                    // Margin-placed in and out (Grid to Grid): the element keeps its attributes where they are, and
                    // the placement below rewrites only their values (Visual Studio moves the element's text as is).
                    ClearOwned(parent, item);
                }
                else
                {
                    ClearPlacement(parent, item);
                }

                created.Content.Insert(created.Content.Count, item);
                if (innerFree)
                {
                    // The new container has no live view yet: its content starts at the union's corner.
                    Rect b = boxes[i];
                    SetPosition(created, new PlacementRequest(item, new Rect(b.X - union.X, b.Y - union.Y, b.Width, b.Height), isResize: false));
                    KeepNaturalSize(item, natural);
                    if (IsZero(item.Properties["Margin"].SourceText))
                    {
                        // An element at the corner needs no margin.
                        Clear(item.Properties["Margin"]);
                    }
                }
                else
                {
                    Clear(item.Properties["Margin"]);
                }
            }

            container = created;
        });
        return result with { Selection = container is { IsAttached: true } ? [container.Element.Index] : [] };
    }

    /// <summary>
    /// Moves a container's children into its parent where they are, and removes the container (Visual Studio's
    /// Ungroup).
    /// </summary>
    /// <param name="index">The container.</param>
    /// <returns>The result, with the former children selected.</returns>
    public CommandResult Ungroup(int index)
    {
        XamlModelItem panel = model.ItemAt(index);
        ModelItem parent = panel.Parent ?? throw new InvalidOperationException("The root element cannot be ungrouped.");
        XamlModelItem[] children = [.. panel.Content.Cast<XamlModelItem>()];
        if (children.Length == 0)
        {
            throw new InvalidOperationException($"{panel.ItemType.Name} has no elements to ungroup.");
        }

        if (children.Length > 1 && !typeof(Panel).IsAssignableFrom(parent.ItemType))
        {
            throw new InvalidOperationException($"{parent.ItemType.Name} holds one element, so the {children.Length} elements cannot move into it.");
        }

        foreach (XamlModelItem child in children)
        {
            if (!CanParent(parent, child.ItemType))
            {
                throw new InvalidOperationException($"{parent.ItemType.Name} cannot take {child.ItemType.Name}.");
            }
        }

        Rect[] boxes = [.. children.Select(BoundsOf)];
        bool parentFree = IsFreeForm(parent);
        CommandResult result = Run($"Ungroup {panel.ItemType.Name}", [], () =>
        {
            int at = parent.Content.IndexOf(panel);
            bool parentMargins = parentFree && !PlacesOnCanvas(parent);
            for (int i = 0; i < children.Length; i++)
            {
                XamlModelItem child = children[i];
                Natural natural = NaturalSize(panel, child);
                if (parentMargins && IsFreeForm(panel) && !PlacesOnCanvas(panel))
                {
                    // Margin-placed in and out: the attributes stay where they are; only their values change.
                    ClearOwned(panel, child);
                }
                else
                {
                    ClearPlacement(panel, child);
                }

                parent.Content.Insert(at + i, child);
                if (parentFree)
                {
                    ClearOwned(parent, child);
                    SetPosition(parent, new PlacementRequest(child, boxes[i], isResize: false));
                    KeepNaturalSize(child, natural);
                }
            }

            parent.Content.Remove(panel);
        });
        return result with { Selection = [.. children.Where(c => c.IsAttached).Select(c => c.Element.Index)] };
    }

    private (XamlModelItem[] Items, ModelItem Parent) Siblings(IReadOnlyList<int> indexes, string command)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        XamlModelItem[] items = [.. indexes.Distinct().Select(model.ItemAt)];
        if (items.Length == 0)
        {
            throw new InvalidOperationException($"Select an element for {command}.");
        }

        ModelItem parent = items[0].Parent ?? throw new InvalidOperationException($"{command} does not apply to the root element.");
        if (items.Any(i => i.Parent != parent))
        {
            throw new InvalidOperationException($"{command} needs elements of the same parent.");
        }

        return (items, parent);
    }

    private static Rect BoundsOf(XamlModelItem item) =>
        item.View?.Bounds ?? throw new InvalidOperationException($"{item.ItemType.Name} is not on the surface.");

    /// <summary>
    /// What an element leaving a container takes off besides the container's attached properties: a Grid or single-child
    /// container places its children with Margin and alignment, so those go too, as in Visual Studio (a Canvas places
    /// with Canvas.Left/Top and a flow panel by order, so their children keep theirs).
    /// </summary>
    internal void ClearPlacement(ModelItem parent, ModelItem item)
    {
        ClearOwned(parent, item);
        PropertyIdentifier[] owned = Isolated<PlacementAdapter, PropertyIdentifier[]>(parent, a => [.. a.GetAttachedProperties(parent)], () => []);
        bool canvas = owned.Any(p => p.DeclaringType == typeof(Canvas));
        if (IsFreeForm(parent) && !canvas)
        {
            Clear(item.Properties["Margin"]);
            Clear(item.Properties["HorizontalAlignment"]);
            Clear(item.Properties["VerticalAlignment"]);
        }
    }

    // Whether a panel places its children with Canvas.Left/Top (rather than Margin and alignment).
    private bool PlacesOnCanvas(ModelItem panel) =>
        Isolated<PlacementAdapter, PropertyIdentifier[]>(panel, a => [.. a.GetAttachedProperties(panel)], () => []).Any(p => p.DeclaringType == typeof(Canvas));

    // Which dimensions of an element size to their content (no Width or Height written, and not stretched by its parent).
    private readonly record struct Natural(bool Width, bool Height);

    private Natural NaturalSize(ModelItem parent, ModelItem item)
    {
        bool canvas = PlacesOnCanvas(parent);
        FrameworkElement? live = item.View?.PlatformObject as FrameworkElement;
        return new Natural(
            !item.Properties["Width"].IsSet && (canvas || (live?.HorizontalAlignment ?? HorizontalAlignment.Stretch) != HorizontalAlignment.Stretch),
            !item.Properties["Height"].IsSet && (canvas || (live?.VerticalAlignment ?? VerticalAlignment.Stretch) != VerticalAlignment.Stretch));
    }

    // An element that sized to its content keeps doing so: a placement does not give it the size it measured (Visual Studio).
    private static void KeepNaturalSize(ModelItem item, Natural natural)
    {
        if (natural.Width)
        {
            Clear(item.Properties["Width"]);
        }

        if (natural.Height)
        {
            Clear(item.Properties["Height"]);
        }
    }

    private void ClearOwned(ModelItem parent, ModelItem item)
    {
        foreach (PropertyIdentifier owned in Isolated<PlacementAdapter, PropertyIdentifier[]>(parent, a => [.. a.GetAttachedProperties(parent)], () => []))
        {
            Clear(item.Properties.Find(owned));
        }
    }

    private static bool IsZero(string? margin) =>
        margin is not null && margin.Split(',').All(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v == 0);

    private static void Clear(ModelProperty property)
    {
        if (property.IsSet)
        {
            property.ClearValue();
        }
    }
}
