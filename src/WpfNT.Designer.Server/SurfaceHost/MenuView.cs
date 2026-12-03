// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// Menus shown open on the surface (Phase 16q), Visual Studio's ContextMenu designer: while an element with a
/// <c>ContextMenu</c>, the ContextMenu or one of its items is selected, the menu is shown below its owner; a MenuItem's
/// parents (and the selected item itself, when it has items) show their submenus. This is view state only: nothing
/// is written to the XAML.
/// </summary>
/// <remarks>
/// <para>
/// A ContextMenu may only be the child of its own Popup, and a submenu lives in the MenuItem's popup, a visual tree of
/// its own; neither can be opened for real offscreen. Each is laid out as a root of its own instead (a ContextMenu, or
/// the popup's unparented child) and drawn by the renderer as a layer above the document (<see cref="Layers"/>), at
/// its place in root coordinates.
/// </para>
/// <para>
/// The open menus are not kept in the per-document view-state map (phase 16c): they follow the selection, and selecting
/// again opens them again; across a reload they are reopened for the selected element's path (<see cref="ShownPath"/>), and
/// after a host restart the server has them shown for the selection before it lays the document out.
/// </para>
/// </remarks>
internal sealed class MenuView(XamlDocument document, IReadOnlyDictionary<object, XamlElement> nodes, FrameworkElement root)
{
    private readonly List<(FrameworkElement Visual, Point Origin)> layers = [];
    private Dictionary<int, FrameworkElement> parts = [];
    private string shownFor = string.Empty;

    /// <summary>Gets the menus shown, outermost first: each laid-out visual and its top left in root coordinates.</summary>
    public IReadOnlyList<(FrameworkElement Visual, Point Origin)> Layers => layers;

    /// <summary>Gets the elements of the document shown in the open menus (the ContextMenu, its items, submenu items).</summary>
    public IReadOnlyDictionary<int, FrameworkElement> Parts => parts;

    /// <summary>Gets the path (<see cref="TemplateScope.PathOf"/>) of the element the menus are shown for, or null.</summary>
    public int[]? ShownPath { get; private set; }

    /// <summary>
    /// Shows the menus for a selected element (or none for -1). Returns whether the shown menus changed. The parts are
    /// added to (and the old ones removed from) <paramref name="live"/>.
    /// </summary>
    public bool ShowFor(int index, Dictionary<int, FrameworkElement> live)
    {
        (XamlElement Owner, XamlElement Menu)? contextMenu = null;
        var open = new List<XamlElement>();
        XamlElement? selected = index >= 0 && index < document.Elements.Count ? document.Elements[index] : null;
        for (XamlElement? e = selected; e is not null; e = e.Parent)
        {
            if (e.LocalName == "MenuItem" && (e != selected || e.Elements.Any(c => !c.IsPropertyElement)))
            {
                open.Insert(0, e);
            }

            if (contextMenu is null && e.LocalName == "ContextMenu" && e.Parent is { IsPropertyElement: true } property
                && property.LocalName.EndsWith(".ContextMenu", StringComparison.Ordinal) && property.Parent is { } owner)
            {
                contextMenu = (owner, e);
            }
        }

        // The owner itself selected: its ContextMenu.
        if (contextMenu is null && selected is not null
            && selected.Elements.FirstOrDefault(c => c.IsPropertyElement && c.LocalName.EndsWith(".ContextMenu", StringComparison.Ordinal))?.Elements.FirstOrDefault(c => c.LocalName == "ContextMenu") is { } menu)
        {
            contextMenu = (selected, menu);
        }

        string key = string.Join(',', (contextMenu is { } c ? [c.Menu.Index] : Array.Empty<int>()).Concat(open.Select(o => o.Index)));
        if (key == shownFor)
        {
            return false;
        }

        Close(live);
        shownFor = key;
        if (key.Length == 0)
        {
            return true;
        }

        ShownPath = selected is null ? null : TemplateScope.PathOf(selected);
        // By index: after an in-place reload the load's elements are those of the text before, at the same indexes.
        var byIndex = new Dictionary<int, FrameworkElement>();
        foreach ((object instance, XamlElement element) in nodes)
        {
            if (instance is FrameworkElement fe)
            {
                byIndex.TryAdd(element.Index, fe);
            }
        }

        if (contextMenu is { } shown && byIndex.TryGetValue(shown.Owner.Index, out FrameworkElement? ownerElement) && ownerElement.ContextMenu is { } liveMenu)
        {
            Rect owner = BoundsOf(ownerElement) ?? Rect.Empty;
            if (!owner.IsEmpty)
            {
                Layout(liveMenu);
                layers.Add((liveMenu, new Point(owner.X, owner.Bottom)));
            }
        }

        foreach (XamlElement item in open)
        {
            if (!byIndex.TryGetValue(item.Index, out FrameworkElement? element) || element is not MenuItem menuItem || BoundsOf(menuItem) is not { IsEmpty: false } at)
            {
                continue;
            }

            menuItem.ApplyTemplate();
            if (menuItem.Template?.FindName("PART_Popup", menuItem) is Popup { Child: FrameworkElement submenu } && System.Windows.Media.VisualTreeHelper.GetParent(submenu) is null)
            {
                Layout(submenu);
                layers.Add((submenu, menuItem.Role == MenuItemRole.TopLevelHeader ? new Point(at.X, at.Bottom) : new Point(at.Right, at.Y)));
            }
        }

        // The document's elements now shown in a layer.
        var shownParts = new Dictionary<int, FrameworkElement>();
        foreach ((int element, FrameworkElement fe) in byIndex)
        {
            if (element < document.Elements.Count && !live.ContainsKey(element) && layers.Any(l => l.Visual == fe || l.Visual.IsAncestorOf(fe)))
            {
                shownParts[element] = fe;
                live[element] = fe;
            }
        }

        parts = shownParts;
        if (layers.Count == 0)
        {
            // Nothing could be shown yet (the owner not laid out): asked again on the next selection.
            shownFor = string.Empty;
            ShownPath = null;
        }

        return true;
    }

    /// <summary>Closes the menus: their parts are no longer live elements.</summary>
    public void Close(Dictionary<int, FrameworkElement> live)
    {
        foreach (int part in parts.Keys)
        {
            live.Remove(part);
        }

        parts = [];
        layers.Clear();
        shownFor = string.Empty;
        ShownPath = null;
    }

    /// <summary>An element's bounds in root coordinates when it is in a shown menu (the innermost layer), else null.</summary>
    public Rect? LayerBounds(FrameworkElement element)
    {
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            (FrameworkElement visual, Point origin) = layers[i];
            if (visual == element || visual.IsAncestorOf(element))
            {
                Rect local = visual == element
                    ? new Rect(0, 0, element.ActualWidth, element.ActualHeight)
                    : element.TransformToAncestor(visual).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                local.Offset(origin.X, origin.Y);
                return local;
            }
        }

        return null;
    }

    private Rect? BoundsOf(FrameworkElement element) =>
        LayerBounds(element) ?? (element == root || root.IsAncestorOf(element) ? LayoutCapture.BoundsIn(element, root) : null);

    private static void Layout(FrameworkElement visual)
    {
        visual.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        visual.Arrange(new Rect(visual.DesiredSize));
        visual.UpdateLayout();
    }
}
