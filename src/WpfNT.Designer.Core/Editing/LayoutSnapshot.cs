// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Hosting;

namespace WpfNT.Designer.Core.Editing;

/// <summary>The laid-out elements of a document (from the surface host), with geometry queries.</summary>
public sealed class LayoutSnapshot
{
    private readonly Dictionary<int, HostElementLayout> byIndex;
    private readonly Dictionary<int, List<HostElementLayout>> children = [];

    /// <summary>Initializes a new instance of the <see cref="LayoutSnapshot"/> class.</summary>
    public LayoutSnapshot(IEnumerable<HostElementLayout> elements)
    {
        byIndex = elements.ToDictionary(e => e.Index);
        foreach (HostElementLayout e in byIndex.Values.OrderBy(e => e.Index))
        {
            if (!children.TryGetValue(e.ParentIndex, out List<HostElementLayout>? list))
            {
                children[e.ParentIndex] = list = [];
            }

            list.Add(e);
        }

        Root = children.TryGetValue(-1, out List<HostElementLayout>? roots) ? roots[0] : null;
        TemplateScope = byIndex.Values.FirstOrDefault(e => e.TemplateOf is not null)?.TemplateOf;
    }

    /// <summary>
    /// Gets the Control whose template the designer edits (Phase 15g), or null. In the scope, hit tests and containers
    /// are the template's parts.
    /// </summary>
    public int? TemplateScope { get; }

    /// <summary>Gets the root element, or null for a document without layout (samples, controls).</summary>
    public HostElementLayout? Root { get; }

    /// <summary>Gets all elements.</summary>
    public IEnumerable<HostElementLayout> Elements => byIndex.Values;

    /// <summary>Gets an element by document index.</summary>
    public HostElementLayout? this[int index] => byIndex.GetValueOrDefault(index);

    /// <summary>Gets the elements whose nearest laid-out ancestor is <paramref name="index"/>, in document order.</summary>
    public IReadOnlyList<HostElementLayout> ChildrenOf(int index) => children.TryGetValue(index, out List<HostElementLayout>? list) ? list : [];

    /// <summary>Gets a value indicating whether <paramref name="index"/> is <paramref name="ancestor"/> or inside it.</summary>
    public bool IsWithin(int index, int ancestor)
    {
        for (HostElementLayout? e = this[index]; e is not null; e = this[e.ParentIndex])
        {
            if (e.Index == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the element at a point: the one latest in document order whose box contains it (descendants come
    /// after their ancestors, later siblings are drawn on top).
    /// </summary>
    public HostElementLayout? HitTest(double x, double y) =>
        byIndex.Values.Where(e => InScope(e) && Contains(e, x, y)).MaxBy(Order);

    /// <summary>
    /// Every element under a point, topmost first (the order <see cref="HitTest"/> picks from): the element a click
    /// selects, then what lies beneath it down to the root (Phase 16l, Alt+click and the Select submenu).
    /// </summary>
    public IReadOnlyList<HostElementLayout> HitStack(double x, double y) =>
        [.. byIndex.Values.Where(e => InScope(e) && Contains(e, x, y)).OrderByDescending(Order)];

    /// <summary>Finds the innermost container at a point that is not one of <paramref name="excluded"/> or inside them.</summary>
    public HostElementLayout? ContainerAt(double x, double y, IReadOnlyCollection<int> excluded) =>
        byIndex.Values
            .Where(e => InScope(e) && e.Container != HostContainerKind.None && Contains(e, x, y) && !excluded.Any(d => IsWithin(e.Index, d)))
            .MaxBy(Order);

    // In a template scope only the template's parts take part; elsewhere every element.
    private bool InScope(HostElementLayout e) => TemplateScope is null || e.TemplateOf is not null;

    // Later in document order is on top; a template's parts are on top of the control they belong to, which comes
    // after the resources that hold them.
    // An open menu's items (Phase 16q) are drawn above the document.
    private static (bool Part, bool Menu, int Index) Order(HostElementLayout e) => (e.TemplateOf is not null, e.InMenu, e.Order ?? e.Index);

    private static bool Contains(HostElementLayout e, double x, double y) =>
        e.Width > 0 && e.Height > 0 && x >= e.X && y >= e.Y && x < e.X + e.Width && y < e.Y + e.Height;
}

/// <summary>Component ids on the protocol: <c>e&lt;index&gt;</c>, the element's position in document order.</summary>
public static class ComponentIds
{
    /// <summary>Gets the id of an element.</summary>
    public static string Of(int index) => "e" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Parses an id; returns -1 when it is not one.</summary>
    public static int Parse(string? id) =>
        id is { Length: > 1 } && id[0] == 'e' && int.TryParse(id.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index) ? index : -1;
}
