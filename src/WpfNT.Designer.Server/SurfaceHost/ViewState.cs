// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// One kind of design-time view state (Phase 16c): what the designer shows of an element without writing it to
/// the source. A later kind (a ScrollViewer's offset, an open ContextMenu) is one more entry in <see cref="Kinds"/>.
/// </summary>
/// <param name="Name">The kind's name in <see cref="HostViewState.Kind"/>.</param>
/// <param name="SourceProperty">The attribute that, written in the source, wins over the state; null for none.</param>
/// <param name="AppliesTo">Whether an element has this kind of state.</param>
/// <param name="Read">The element's state as invariant text.</param>
/// <param name="Write">Shows a state on the element; false when it does not fit (the entry is dropped).</param>
internal sealed record ViewStateKind(
    string Name,
    string? SourceProperty,
    Func<FrameworkElement, bool> AppliesTo,
    Func<FrameworkElement, string> Read,
    Func<FrameworkElement, string, bool> Write)
{
    /// <summary>The kinds of view state the designer keeps.</summary>
    public static readonly ViewStateKind[] Kinds =
    [
        // The shown tab (a TabControl, or another Selector a designer shows an item of).
        new("SelectedIndex", "SelectedIndex", e => e is Selector, e => ((Selector)e).SelectedIndex.ToString(CultureInfo.InvariantCulture), (e, value) =>
        {
            var selector = (Selector)e;
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) || index < -1 || index >= selector.Items.Count)
            {
                return false;
            }

            selector.SelectedIndex = index;
            return true;
        }),

        // An Expander opened (or closed) on the surface.
        new("IsExpanded", "IsExpanded", e => e is Expander, e => ((Expander)e).IsExpanded ? "True" : "False", (e, value) =>
        {
            if (!bool.TryParse(value, out bool expanded))
            {
                return false;
            }

            ((Expander)e).IsExpanded = expanded;
            return true;
        }),

        // A ScrollViewer's content scrolled on the surface (Phase 16e): "horizontal,vertical" offsets. The offsets are
        // read-only properties, so no source property stands for them. Scrolling takes effect at the next layout.
        new("ScrollOffset", null, e => e is ScrollViewer, e => FormatOffset((ScrollViewer)e), (e, value) =>
        {
            string[] parts = value.Split(',');
            if (parts.Length != 2
                || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double horizontal)
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double vertical)
                || !double.IsFinite(horizontal) || !double.IsFinite(vertical) || horizontal < 0 || vertical < 0)
            {
                return false;
            }

            var viewer = (ScrollViewer)e;
            viewer.ScrollToHorizontalOffset(horizontal);
            viewer.ScrollToVerticalOffset(vertical);
            viewer.UpdateLayout();
            return true;
        }),
    ];

    /// <summary>A ScrollViewer's offsets as the ScrollOffset state's text.</summary>
    public static string FormatOffset(ScrollViewer viewer) =>
        string.Create(CultureInfo.InvariantCulture, $"{viewer.HorizontalOffset:R},{viewer.VerticalOffset:R}");
}

/// <summary>
/// The design-time view state of one document in the surface host (Phase 16c): a map from (element, kind) to the
/// state the designer shows. Entries follow their model items through the designer's own edits, travel as element
/// paths (<see cref="TemplateScope.PathOf"/>) to the next load of the document and to a restarted host, and are dropped
/// with their element, when another element takes the path, or when the source writes the property they stand for.
/// Use on the UI thread.
/// </summary>
internal sealed class ViewState
{
    private readonly Dictionary<(XamlModelItem Item, string Kind), Entry> entries = [];

    private sealed record Entry(string Element, string Value, string? Source);

    /// <summary>Gets the states of the live elements, by load index and kind, to compare with after a designer action.</summary>
    public static Dictionary<(int Index, string Kind), string> Snapshot(IReadOnlyDictionary<int, FrameworkElement> live)
    {
        var states = new Dictionary<(int, string), string>();
        foreach ((int index, FrameworkElement element) in live)
        {
            foreach (ViewStateKind kind in ViewStateKind.Kinds)
            {
                if (kind.AppliesTo(element) && Guarded(kind, () => kind.Read(element)) is { } value)
                {
                    states[(index, kind.Name)] = value;
                }
            }
        }

        return states;
    }

    /// <summary>
    /// Keeps the states the designer changed since <paramref name="before"/> on the elements a designer action worked on
    /// (<paramref name="touched"/>, load indexes: the selection behaviors' owners or a smart tag's element, with their
    /// parents). A state that changed as a side effect elsewhere (a binding to the shown tab, a first layout) is not kept,
    /// nor one whose source property is bound or set by a markup extension.
    /// </summary>
    public void Record(Dictionary<(int Index, string Kind), string> before, IReadOnlyDictionary<int, FrameworkElement> live, XamlModelService model, IEnumerable<int> touched)
    {
        var after = Snapshot(live.Where(l => touched.Contains(l.Key)).ToDictionary(l => l.Key, l => l.Value));
        foreach (((int index, string kindName), string value) in after)
        {
            if (!before.TryGetValue((index, kindName), out string? old) || old == value
                || model.Document.Elements.Select(model.ItemFor).FirstOrDefault(i => i.LoadIndex == index) is not { IsAttached: true } item)
            {
                continue;
            }

            ViewStateKind kind = ViewStateKind.Kinds.First(k => k.Name == kindName);
            XamlElement element = item.Element;
            if (!Bound(element, kind))
            {
                entries[(item, kindName)] = new Entry(element.LocalName, value, kind.SourceProperty is { } p ? element.Attribute(p)?.Value : null);
            }
        }
    }

    // Whether the source sets a kind's property with a markup extension (a binding, a resource) or a property element:
    // showing a local value there would hide it and could push into design-time data.
    private static bool Bound(XamlElement element, ViewStateKind kind) =>
        kind.SourceProperty is { } property
        && ((element.Attribute(property)?.Value.TrimStart() is { } value && value.StartsWith('{') && !value.StartsWith("{}", StringComparison.Ordinal))
            || element.Elements.Any(c => c.IsPropertyElement && c.LocalName.EndsWith("." + property, StringComparison.Ordinal)));

    // Runs extension-reachable code (a control's own property logic): a failure drops the state, with a warning that
    // names only the kind and the exception's type.
    private static T? Guarded<T>(ViewStateKind kind, Func<T> run)
    {
        try
        {
            return run();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            HostStderr.Write($"warning: a design-time view state ({kind.Name}) was dropped: {e.GetType().Name}");
            return default;
        }
    }

    /// <summary>Gets the entries as paths in the model's current document; items no longer in it are left out.</summary>
    public HostViewState[] Export() =>
    [
        .. entries
            .Where(e => e.Key.Item.IsAttached)
            .Select(e => new HostViewState(TemplateScope.PathOf(e.Key.Item.Element), e.Value.Element, e.Key.Kind, e.Value.Value, e.Value.Source))
            .OrderBy(s => s.Path.Length),
    ];

    /// <summary>
    /// Shows the states on a freshly loaded document (outer elements first, so a state inside a restored tab finds its
    /// element live) and keeps those that still fit. <paramref name="live"/> gives the live element of a load index after
    /// the states so far are shown. Returns whether the view changed.
    /// </summary>
    public bool Apply(IEnumerable<HostViewState> states, XamlDocument loaded, XamlDocument? from, XamlModelService model, Func<int, FrameworkElement?> live)
    {
        bool changed = false;
        Func<XamlElement, XamlElement?> follow = from is null ? e => e : Follow(from, loaded);
        foreach (HostViewState state in states.OrderBy(s => s.Path.Length))
        {
            if (TemplateScope.AtPath(from ?? loaded, state.Path) is not { } old || follow(old) is not { } element || element.LocalName != state.Element
                || ViewStateKind.Kinds.FirstOrDefault(k => k.Name == state.Kind) is not { } kind || Bound(element, kind)
                || (kind.SourceProperty is { } property && element.Attribute(property)?.Value != state.Source)
                || live(element.Index) is not { } view || !kind.AppliesTo(view))
            {
                continue;
            }

            // False: already shown; true: shown now; null: the state does not fit or the control threw (dropped).
            bool? wrote = Guarded<bool?>(kind, () => kind.Read(view) == state.Value ? false : kind.Write(view, state.Value) ? true : null);
            if (wrote is not bool written)
            {
                continue;
            }

            changed |= written;

            XamlModelItem? item = model.Document.Elements.Select(model.ItemFor).FirstOrDefault(i => i.LoadIndex == element.Index);
            if (item is not null)
            {
                entries[(item, kind.Name)] = new Entry(state.Element, state.Value, state.Source);
            }
        }

        return changed;
    }

    /// <summary>
    /// Follows elements from one text of a document to the next (Phase 16c): the texts differ in one region,
    /// between a common prefix and suffix, as after a designer edit or typing. An element before or after the region keeps
    /// its place (shifted after it); an element around the region is the same element when the element at its place in
    /// the new text is around the new region too, and either keeps its start tag (changed content) or had only its start
    /// tag edited with no element added or removed (an attribute edit). The region can be placed two ways when the edit's
    /// ends repeat nearby text (deleting, putting back or moving one of two similar siblings); both are tried, and when
    /// they disagree the element is not followed. Anything else was replaced or removed (null). Edits in several places
    /// make one wider region, so elements between them lose their state: dropping a state is preferred to moving it.
    /// </summary>
    public static Func<XamlElement, XamlElement?> Follow(XamlDocument before, XamlDocument after)
    {
        string a = before.Text, b = after.Text;
        var starts = new Dictionary<int, XamlElement>();
        foreach (XamlElement e in after.Elements)
        {
            starts.TryAdd(e.Span.Start, e);
        }

        (int Prefix, int Suffix)[] regions = [Region(a, b, prefixFirst: true), Region(a, b, prefixFirst: false)];
        bool sameShape = before.Elements.Count == after.Elements.Count;
        return element =>
        {
            XamlElement?[] found = [.. regions.Select(r => Follow(element, r.Prefix, r.Suffix))];
            return found[0] is null ? found[1] : found[1] is null || found[1] == found[0] ? found[0] : null;
        };

        XamlElement? Follow(XamlElement element, int prefix, int suffix)
        {
            int start = element.Span.Start;
            int end = element.Span.End;
            int changedEndA = a.Length - suffix;
            int changedEndB = b.Length - suffix;
            bool around = start < prefix && end >= changedEndA;
            int? moved = end <= prefix || around ? start : start >= changedEndA ? start + (b.Length - a.Length) : null;
            if (moved is not int at || !starts.TryGetValue(at, out XamlElement? found) || found.LocalName != element.LocalName
                || (around && found.Span.End < changedEndB))
            {
                return null;
            }

            bool sameTag = StartTag(a, element) == StartTag(b, found);
            bool ownAttributes = around && sameShape && changedEndA <= element.StartTag.End && changedEndB <= found.StartTag.End;
            return sameTag || ownAttributes ? found : null;
        }

        // The start tag without its end: an empty element that gets its first child (`<Menu/>` to `<Menu>…</Menu>`, an
        // editor's first item) or loses its last one keeps its tag.
        static string StartTag(string text, XamlElement e) => text.Substring(e.StartTag.Start, e.StartTag.Length).TrimEnd('>', '/', ' ', '\t', '\r', '\n');
    }

    // The common prefix and suffix of two texts (the changed region lies between them), the prefix or the suffix taken
    // as long as it goes first.
    private static (int Prefix, int Suffix) Region(string a, string b, bool prefixFirst)
    {
        int shortest = Math.Min(a.Length, b.Length);
        int prefix = 0;
        int suffix = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            if ((pass == 0) == prefixFirst)
            {
                while (prefix < shortest - suffix && a[prefix] == b[prefix])
                {
                    prefix++;
                }
            }
            else
            {
                while (suffix < shortest - prefix && a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix])
                {
                    suffix++;
                }
            }
        }

        return (prefix, suffix);
    }
}
