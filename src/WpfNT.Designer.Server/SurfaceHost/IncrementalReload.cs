// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// Updates the live tree in place when an edit only changed attribute values (Phase 15g): a move, a resize or a
/// property edit sets the changed dependency properties on the objects the load created, instead of loading the whole
/// document again. Since Phase 16h an element added, removed, moved or reparented in a <c>Panel</c>'s children,
/// an <c>ItemsControl</c>'s items, a <c>ContentControl</c>'s content or a <c>Decorator</c>'s child is applied in place
/// too: the new element is loaded alone with the document's namespaces and inserted, a removed one is taken out, and a
/// moved one keeps its live object. Anything else (text content, markup extensions, x: and prefixed attributes, names,
/// styles, templates and resources, Window roots and properties a <c>d:</c> value overrides, other parents, a load with
/// problems) is left to a full reload; nothing is changed then.
/// </summary>
internal static partial class IncrementalReload
{
    // Elements whose objects are shared, sealed or deferred once loaded: their changes need a reload.
    private static readonly HashSet<string> Deferred = new(StringComparer.Ordinal)
    {
        "Style", "ControlTemplate", "DataTemplate", "HierarchicalDataTemplate", "ItemsPanelTemplate", "ResourceDictionary",
        "Setter", "Trigger", "DataTrigger", "MultiTrigger", "EventTrigger", "VisualStateGroup", "VisualState", "Storyboard",
    };

    // Property elements whose values are resources, styles, templates or deferred content (Phase 16h): an added, removed
    // or moved element with one of them reloads.
    private static readonly string[] DeferredProperties = ["Resources", "Style", "Template", "Triggers", "ItemsPanel", "ContextMenu", "ToolTip"];

    /// <summary>
    /// Applies the attribute changes from <paramref name="before"/> to <paramref name="after"/> to the live objects of
    /// <paramref name="load"/>. Returns false, having changed nothing, when the edit is more than that.
    /// </summary>
    public static bool TryApply(XamlDocument before, XamlDocument after, LoadResult load) => TryApply(before, after, load, null, out _, structural: false);

    /// <summary>
    /// Applies the change from <paramref name="before"/> to <paramref name="after"/> to the live objects of
    /// <paramref name="load"/>: attribute values, and since Phase 16h one element added, removed or moved (see the type).
    /// Returns false, having changed nothing, when the edit needs a reload; otherwise <paramref name="updated"/> maps the
    /// live objects to <paramref name="after"/>'s elements. Without <paramref name="structural"/>, attribute values only.
    /// </summary>
    public static bool TryApply(XamlDocument before, XamlDocument after, LoadResult load, Uri? baseUri, out LoadResult updated, bool structural = true, (int Start, int Length)? removed = null)
    {
        updated = load;
        if (load.Diagnostics.Count > 0)
        {
            // A load with problems: an element shown as a placeholder gets the new values on the placeholder, and
            // the problem would stay after the edit that fixes it; only a load says what is still wrong.
            return false;
        }

        var live = new Dictionary<int, DependencyObject>();
        foreach ((object instance, XamlElement element) in load.Nodes)
        {
            if (instance is DependencyObject d)
            {
                live.TryAdd(element.Index, d);
            }
        }

        if (before.Elements.Count == after.Elements.Count && Skeleton(before) == Skeleton(after))
        {
            if (!TryAttributeChanges(Enumerable.Range(0, after.Elements.Count).Select(i => (before.Elements[i], after.Elements[i])), live, out var attributeChanges))
            {
                return false;
            }

            Set(attributeChanges);
            return true;
        }

        if (!structural || !TryStructural(before, after, load, live, baseUri, removed, out Structural? edit))
        {
            return false;
        }

        edit!.Apply();
        updated = load.WithNodes(edit.Nodes);
        return true;
    }

    private static void Set(List<(DependencyObject Target, DependencyProperty Property, object? Value)> changes)
    {
        foreach ((DependencyObject target, DependencyProperty property, object? value) in changes)
        {
            if (value == DependencyProperty.UnsetValue)
            {
                target.ClearValue(property);
            }
            else
            {
                target.SetValue(property, value);
            }
        }
    }

    // The attribute changes between paired elements (the old one's live object, the new one's attributes), converted;
    // false when one of them needs a reload.
    private static bool TryAttributeChanges(IEnumerable<(XamlElement Old, XamlElement Now)> pairs, Dictionary<int, DependencyObject> live, out List<(DependencyObject Target, DependencyProperty Property, object? Value)> changes)
    {
        changes = [];
        foreach ((XamlElement old, XamlElement now) in pairs)
        {
            if (old.Name != now.Name)
            {
                return false;
            }

            var oldValues = old.Attributes.ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal);
            var newValues = now.Attributes.ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal);
            foreach (string name in oldValues.Keys.Union(newValues.Keys))
            {
                string? was = oldValues.GetValueOrDefault(name);
                string? value = newValues.GetValueOrDefault(name);
                if (was == value)
                {
                    continue;
                }

                // A Window's values are drawn by the designer's frame, and a d: value overrides the real one on the
                // surface (Phase 16p): both need the loader.
                if (!live.TryGetValue(old.Index, out DependencyObject? target) || InsideDeferred(now) || target is Freezable { IsFrozen: true }
                    || target is Window or System.Windows.Controls.Page || XamlLoader.DesignOverrideAttribute(now, name) is not null
                    || name.Contains(':', StringComparison.Ordinal) || name is "Name" or "Visibility" or "Style" or "Template"
                    || IsMarkup(was) || IsMarkup(value)
                    || (value is null && !IsFrameworkType(target.GetType()))
                    || Resolve(now, name, target) is not { } property
                    || !TryConvert(target, property, name, value, out object? converted))
                {
                    return false;
                }

                changes.Add((target, property, converted));
            }
        }

        return true;
    }

    // Whether a type is WPF's own. Clearing a removed attribute's value gives a control from elsewhere (the project's, a
    // vendor's) the property's default, not what its constructor set (WPF-3: an undone resize collapsed a Badge whose
    // constructor sizes it): only a load builds it as the text says.
    private static bool IsFrameworkType(Type type) =>
        type.Assembly == typeof(FrameworkElement).Assembly || type.Assembly == typeof(UIElement).Assembly || type.Assembly == typeof(DependencyObject).Assembly;

    // ---------------------------------------------------------------- structural edits (Phase 16h)

    // Where an element sits in its parent's live object.
    private enum Slot
    {
        Children,
        Items,
        Content,
        Child,
    }

    // One structural edit, checked and prepared: Apply only changes the tree (nothing can fail by then but the tree's
    // own property handlers, which the caller turns into a reload).
    private sealed class Structural
    {
        public required Dictionary<object, XamlElement> Nodes { get; init; }

        public required List<(DependencyObject Target, DependencyProperty Property, object? Value)> Changes { get; init; }

        public (object Parent, Slot Slot, object Item)? Remove { get; init; }

        public (object Parent, Slot Slot, object Item, int Position)? Insert { get; init; }

        public void Apply()
        {
            if (Remove is var (from, fromSlot, removed))
            {
                switch (fromSlot)
                {
                    case Slot.Children:
                        ((Panel)from).Children.Remove((UIElement)removed);
                        break;
                    case Slot.Items:
                        ((ItemsControl)from).Items.Remove(removed);
                        break;
                    case Slot.Content:
                        ((ContentControl)from).ClearValue(ContentControl.ContentProperty);
                        break;
                    case Slot.Child:
                        ((Decorator)from).Child = null;
                        break;
                }
            }

            if (Insert is var (to, toSlot, item, position))
            {
                switch (toSlot)
                {
                    case Slot.Children:
                        ((Panel)to).Children.Insert(position, (UIElement)item);
                        break;
                    case Slot.Items:
                        ((ItemsControl)to).Items.Insert(position, item);
                        break;
                    case Slot.Content:
                        ((ContentControl)to).Content = item;
                        break;
                    case Slot.Child:
                        ((Decorator)to).Child = (UIElement)item;
                        break;
                }
            }

            Set(Changes);
        }
    }

    private static bool TryStructural(XamlDocument before, XamlDocument after, LoadResult load, Dictionary<int, DependencyObject> live, Uri? baseUri, (int Start, int Length)? deleted, out Structural? edit)
    {
        // Several readings can fit the texts (identical neighbours); the first that can be applied is taken, the one that
        // removes the element the designer deleted (its span known) first.
        IEnumerable<(XamlElement? Removed, XamlElement? Added)> readings = Matches(before, after);
        if (deleted is var (start, length))
        {
            readings = readings.ToList().OrderBy(r => r.Removed is { } y && y.Span.Start == start && y.Span.Length == length ? 0 : 1);
        }

        foreach ((XamlElement? removed, XamlElement? added) in readings)
        {
            if (TryStructural(before, after, load, live, baseUri, removed, added, out edit))
            {
                return true;
            }
        }

        edit = null;
        return false;
    }

    private static bool TryStructural(XamlDocument before, XamlDocument after, LoadResult load, Dictionary<int, DependencyObject> live, Uri? baseUri, XamlElement? removed, XamlElement? added, out Structural? edit)
    {
        edit = null;

        // The elements outside the removed and added subtrees, paired in order.
        (int start, int count) cutBefore = removed is null ? (-1, 0) : (removed.Index, SubtreeCount(before, removed));
        (int start, int count) cutAfter = added is null ? (-1, 0) : (added.Index, SubtreeCount(after, added));
        XamlElement[] restBefore = [.. before.Elements.Where(e => !Within(e.Index, cutBefore))];
        XamlElement[] restAfter = [.. after.Elements.Where(e => !Within(e.Index, cutAfter))];
        if (restBefore.Length != restAfter.Length)
        {
            return false;
        }

        var pairs = new List<(XamlElement Old, XamlElement Now)>();
        for (int i = 0; i < restBefore.Length; i++)
        {
            if (restBefore[i].Name != restAfter[i].Name || restBefore[i].IsPropertyElement != restAfter[i].IsPropertyElement)
            {
                return false;
            }

            pairs.Add((restBefore[i], restAfter[i]));
        }

        if ((removed is not null && !Movable(before, removed)) || (added is not null && !Movable(after, added)))
        {
            return false;
        }

        // Text the comparison above took as insignificant (whitespace between tags) must be so: an element's text may
        // differ only in whitespace, and not where whitespace counts (inlines, xml:space).
        foreach ((XamlElement old, XamlElement now) in pairs)
        {
            string oldText = string.Concat(old.Children.OfType<XamlText>().Select(t => t.Value));
            string newText = string.Concat(now.Children.OfType<XamlText>().Select(t => t.Value));
            if (oldText != newText && (!string.IsNullOrWhiteSpace(oldText) || !string.IsNullOrWhiteSpace(newText)
                || (live.TryGetValue(old.Index, out DependencyObject? holder) && ContentPropertyOf(holder) == "Inlines") || PreservesSpace(now)))
            {
                return false;
            }
        }

        // A moved element keeps its live object when its subtree is the same apart from attributes and whitespace.
        bool reuse = removed is not null && added is not null && cutBefore.count == cutAfter.count
            && Enumerable.Range(0, cutBefore.count).All(k => before.Elements[cutBefore.start + k].Name == after.Elements[cutAfter.start + k].Name)
            && Normalize(Skeleton(before, removed.Span.Start, removed.Span.End, null)) == Normalize(Skeleton(after, added.Span.Start, added.Span.End, null));
        if (reuse)
        {
            for (int k = 0; k < cutBefore.count; k++)
            {
                pairs.Add((before.Elements[cutBefore.start + k], after.Elements[cutAfter.start + k]));
            }
        }

        var oldOf = pairs.ToDictionary(p => p.Now.Index, p => p.Old);
        (object Parent, Slot Slot, object Item)? remove = null;
        (object Parent, Slot Slot, object Item, int Position)? insert = null;
        object? removedObject = null;
        if (removed is not null)
        {
            if (removed.Parent is not { IsPropertyElement: false } parent || !live.TryGetValue(parent.Index, out DependencyObject? owner)
                || !live.TryGetValue(removed.Index, out DependencyObject? item) || SlotOf(owner, parent) is not { } slot
                || !Holds(owner, slot, item))
            {
                return false;
            }

            // Content and Child: the parent has no content left in the new text, but for the element moved there.
            if (slot is Slot.Content or Slot.Child && !(added is not null && added.Parent is { } newParent && oldOf.GetValueOrDefault(newParent.Index) == parent))
            {
                if (!pairs.Any(p => p.Old == parent) || HasContent(pairs.First(p => p.Old == parent).Now, except: null))
                {
                    return false;
                }
            }

            removedObject = item;
            remove = (owner, slot, item);
        }

        var nodes = new Dictionary<object, XamlElement>(ReferenceEqualityComparer.Instance);
        if (added is not null)
        {
            if (added.Parent is not { IsPropertyElement: false } parent || !oldOf.TryGetValue(parent.Index, out XamlElement? oldParent)
                || !live.TryGetValue(oldParent.Index, out DependencyObject? owner) || SlotOf(owner, parent) is not { } slot)
            {
                return false;
            }

            object? item = reuse ? removedObject : null;
            if (item is null)
            {
                if (LoadAlone(after, added, baseUri) is not { } fresh)
                {
                    return false;
                }

                item = fresh.Instance;
                foreach ((object instance, XamlElement element) in fresh.Nodes)
                {
                    nodes[instance] = element;
                }
            }

            XamlElement[] siblings = [.. parent.Elements.Where(e => !e.IsPropertyElement)];
            int position = Array.IndexOf(siblings, added);
            bool sameParent = remove is { } r && ReferenceEquals(r.Parent, owner);
            switch (slot)
            {
                case Slot.Children when item is not UIElement:
                case Slot.Child when item is not UIElement:
                    return false;
                case Slot.Children:
                    if (((Panel)owner).Children.Count - (sameParent ? 1 : 0) != siblings.Length - 1)
                    {
                        return false;
                    }

                    break;
                case Slot.Items:
                    if (((ItemsControl)owner).Items.Count - (sameParent ? 1 : 0) != siblings.Length - 1)
                    {
                        return false;
                    }

                    break;
                default:
                    // Content and Child: the element is the parent's only content, and the parent had none left.
                    if (siblings.Length != 1 || HasContent(parent, except: added) || (!sameParent && !IsEmpty(owner, slot)))
                    {
                        return false;
                    }

                    break;
            }

            insert = (owner, slot, item, position);
        }

        if (!TryAttributeChanges(pairs, live, out var changes))
        {
            return false;
        }

        var newOf = pairs.ToDictionary(p => p.Old.Index, p => p.Now);
        foreach ((object instance, XamlElement element) in load.Nodes)
        {
            if (newOf.TryGetValue(element.Index, out XamlElement? now))
            {
                nodes[instance] = now;
            }
        }

        edit = new Structural { Nodes = nodes, Changes = changes, Remove = remove, Insert = insert };
        return true;
    }

    private static bool Within(int index, (int Start, int Count) cut) => cut.Count > 0 && index >= cut.Start && index < cut.Start + cut.Count;

    // The number of elements of an element's subtree (itself included): its descendants follow it in document order.
    private static int SubtreeCount(XamlDocument document, XamlElement element)
    {
        int count = 1;
        while (element.Index + count < document.Elements.Count && document.Elements[element.Index + count].Span.Start < element.Span.End)
        {
            count++;
        }

        return count;
    }

    // The readings of the change as one element removed from before and one added in after (either may be null, not
    // both) such that the rest of both texts is the same but for attributes and whitespace between tags. The candidates
    // come from where the element sequences (name and depth) stop agreeing from either end (both ways, start or end
    // first), with their ancestors; an element whose whole text is the same in both (a move) is tried first, so it keeps
    // its live object.
    private static IEnumerable<(XamlElement? Removed, XamlElement? Added)> Matches(XamlDocument before, XamlDocument after)
    {
        int nb = before.Elements.Count;
        int na = after.Elements.Count;
        var fromBefore = new List<XamlElement>();
        var fromAfter = new List<XamlElement>();
        foreach (bool prefixFirst in new[] { true, false })
        {
            (int prefix, int suffix) = Align(before, after, prefixFirst);
            foreach (XamlElement e in Ends(before, prefix, nb - suffix).Where(e => !fromBefore.Contains(e)))
            {
                fromBefore.Add(e);
            }

            foreach (XamlElement e in Ends(after, prefix, na - suffix).Where(e => !fromAfter.Contains(e)))
            {
                fromAfter.Add(e);
            }
        }

        var tries = new List<(XamlElement? Y, XamlElement? X)>();
        foreach (XamlElement x in fromAfter)
        {
            string text = Normalize(Text(after, x));
            tries.AddRange(before.Elements.Where(y => y.Parent is not null && !y.IsPropertyElement && y.Name == x.Name && Normalize(Text(before, y)) == text).Select(y => ((XamlElement?)y, (XamlElement?)x)));
        }

        foreach (XamlElement y in fromBefore)
        {
            string text = Normalize(Text(before, y));
            tries.AddRange(after.Elements.Where(x => x.Parent is not null && !x.IsPropertyElement && x.Name == y.Name && Normalize(Text(after, x)) == text).Select(x => ((XamlElement?)y, (XamlElement?)x)));
        }

        foreach (XamlElement? y in fromBefore.Prepend(null))
        {
            foreach (XamlElement? x in fromAfter.Prepend(null))
            {
                tries.Add((y, x));
            }
        }

        foreach ((XamlElement? y, XamlElement? x) in tries.Distinct())
        {
            if ((y is null && x is null)
                || nb - (y is null ? 0 : SubtreeCount(before, y)) != na - (x is null ? 0 : SubtreeCount(after, x)))
            {
                continue;
            }

            if (Normalize(Skeleton(before, 0, before.Text.Length, y is null ? null : Cut(before.Text, y)))
                == Normalize(Skeleton(after, 0, after.Text.Length, x is null ? null : Cut(after.Text, x))))
            {
                yield return (y, x);
            }
        }
    }

    // Where the element sequences (name and depth) stop agreeing from the start and from the end, the start or the end
    // taken as far as it goes first (they differ next to identical elements).
    private static (int Prefix, int Suffix) Align(XamlDocument before, XamlDocument after, bool prefixFirst)
    {
        int nb = before.Elements.Count;
        int na = after.Elements.Count;
        int prefix = 0;
        int suffix = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            if ((pass == 0) == prefixFirst)
            {
                while (prefix < nb - suffix && prefix < na - suffix && SameToken(before.Elements[prefix], after.Elements[prefix]))
                {
                    prefix++;
                }
            }
            else
            {
                while (suffix < nb - prefix && suffix < na - prefix && SameToken(before.Elements[nb - 1 - suffix], after.Elements[na - 1 - suffix]))
                {
                    suffix++;
                }
            }
        }

        return (prefix, suffix);
    }

    private static string Text(XamlDocument document, XamlElement element) => document.Text.Substring(element.Span.Start, element.Span.Length);

    // Two elements at the same place of the sequence: the same name at the same depth.
    private static bool SameToken(XamlElement a, XamlElement b) => a.Name == b.Name && Depth(a) == Depth(b);

    private static int Depth(XamlElement element)
    {
        int depth = 0;
        for (XamlElement? e = element.Parent; e is not null; e = e.Parent)
        {
            depth++;
        }

        return depth;
    }

    // The object elements (not the root) at either end of the part [from, to) of the element sequence that differs, and
    // the last one's ancestors in that part.
    private static List<XamlElement> Ends(XamlDocument document, int from, int to)
    {
        var found = new List<XamlElement>();
        void Add(XamlElement? e)
        {
            if (e is { Parent: not null, IsPropertyElement: false } && e.Index >= from && !found.Contains(e))
            {
                found.Add(e);
            }
        }

        if (from < to)
        {
            Add(document.Elements[from]);
            for (XamlElement? e = document.Elements[to - 1]; e is not null && e.Index >= from; e = e.Parent)
            {
                Add(e);
            }
        }

        return found;
    }

    // An element's text with the whitespace before it, the part an added or removed element takes.
    private static (int Start, int End) Cut(string text, XamlElement element)
    {
        int start = element.Span.Start;
        while (start > 0 && char.IsWhiteSpace(text[start - 1]))
        {
            start--;
        }

        return (start, element.Span.End);
    }

    // Skeletons equal up to whitespace between tags and an empty element written as <X/> or <X></X>.
    private static string Normalize(string skeleton) =>
        EmptyElement().Replace(BetweenTags().Replace(skeleton, "><"), "<$1></$1>");

    [System.Text.RegularExpressions.GeneratedRegex(@">\s+<")]
    private static partial System.Text.RegularExpressions.Regex BetweenTags();

    [System.Text.RegularExpressions.GeneratedRegex(@"<([\w:.]+)\s*/>")]
    private static partial System.Text.RegularExpressions.Regex EmptyElement();

    // Whether an added, removed or moved element can be applied in place: no names, prefixed or x: attributes, markup
    // extensions, namespace declarations, resources, styles or templates in it, and not inside resources, styles or
    // templates.
    private static bool Movable(XamlDocument document, XamlElement element)
    {
        if (InsideDeferred(element))
        {
            return false;
        }

        int count = SubtreeCount(document, element);
        for (int k = 0; k < count; k++)
        {
            XamlElement e = document.Elements[element.Index + k];
            if (Deferred.Contains(e.LocalName)
                || (e.IsPropertyElement && DeferredProperties.Any(p => e.LocalName.EndsWith("." + p, StringComparison.Ordinal) || e.LocalName.EndsWith(p, StringComparison.Ordinal)))
                || e.Attributes.Any(a => a.Name.Contains(':', StringComparison.Ordinal) || a.Name is "Name" or "xmlns" || IsMarkup(a.Value)))
            {
                return false;
            }
        }

        return true;
    }

    // The live collection or property an element's child goes in, for the parents this handles: by the base class, and
    // only when the type's XAML content property is that one (a derived control may name another).
    private static Slot? SlotOf(DependencyObject owner, XamlElement parent)
    {
        Slot? slot = owner switch
        {
            Window => null,
            Panel => Slot.Children,
            ItemsControl items when items.ItemsSource is null && parent.Attribute("ItemsSource") is null => Slot.Items,
            ContentControl when parent.Attribute("Content") is null => Slot.Content,
            Decorator when parent.Attribute("Child") is null => Slot.Child,
            _ => null,
        };
        return slot is { } s && ContentPropertyOf(owner) == s.ToString() && !PreservesSpace(parent) ? s : null;
    }

    private static string? ContentPropertyOf(object owner) => owner.GetType().GetCustomAttribute<ContentPropertyAttribute>(inherit: true)?.Name;

    // Whether whitespace counts in an element (xml:space="preserve" on it or around it).
    private static bool PreservesSpace(XamlElement element)
    {
        for (XamlElement? e = element; e is not null; e = e.Parent)
        {
            if (e.Attribute("xml:space") is { } space)
            {
                return space.Value == "preserve";
            }
        }

        return false;
    }

    private static bool Holds(DependencyObject owner, Slot slot, object item) => slot switch
    {
        Slot.Children => item is UIElement u && ((Panel)owner).Children.Contains(u),
        Slot.Items => ((ItemsControl)owner).Items.Contains(item),
        Slot.Content => ReferenceEquals(((ContentControl)owner).Content, item),
        _ => ReferenceEquals(((Decorator)owner).Child, item),
    };

    private static bool IsEmpty(DependencyObject owner, Slot slot) => slot switch
    {
        Slot.Content => ((ContentControl)owner).Content is null,
        Slot.Child => ((Decorator)owner).Child is null,
        _ => true,
    };

    // Whether an element has content in the text (child object elements or text) besides the given one.
    private static bool HasContent(XamlElement element, XamlElement? except) =>
        element.Children.Any(c => c is XamlElement { IsPropertyElement: false } e ? e != except : c is XamlText { IsWhitespace: false });

    // Loads an element alone, with the namespaces declared around it, and maps what it created to the document's
    // elements; null when it has problems (the full reload reports them).
    private static (object Instance, Dictionary<object, XamlElement> Nodes)? LoadAlone(XamlDocument document, XamlElement element, Uri? baseUri)
    {
        var declarations = new Dictionary<string, string>(StringComparer.Ordinal);
        for (XamlElement? e = element.Parent; e is not null; e = e.Parent)
        {
            foreach (XamlAttribute a in e.Attributes.Where(a => a.Name == "xmlns" || a.Name.StartsWith("xmlns:", StringComparison.Ordinal)))
            {
                declarations.TryAdd(a.Name, a.Value);
            }
        }

        string text = document.Text.Substring(element.Span.Start, element.Span.Length);
        int nameEnd = element.NameSpan.End - element.Span.Start;
        var declared = new StringBuilder();
        foreach ((string name, string value) in declarations)
        {
            declared.Append(' ').Append(name).Append("=\"").Append(System.Security.SecurityElement.Escape(value)).Append('"');
        }

        XamlDocument fragment;
        try
        {
            fragment = XamlDocument.Parse(text.Insert(nameEnd, declared.ToString()));
        }
        catch (XamlSyntaxException)
        {
            return null;
        }

        LoadResult loaded = XamlLoader.Load(fragment, baseUri);
        if (loaded.Diagnostics.Count > 0 || fragment.Elements.Count != SubtreeCount(document, element))
        {
            return null;
        }

        var nodes = new Dictionary<object, XamlElement>(ReferenceEqualityComparer.Instance);
        foreach ((object instance, XamlElement e) in loaded.Nodes)
        {
            nodes[instance] = document.Elements[element.Index + e.Index];
        }

        return (loaded.RootInstance, nodes);
    }

    // The text without its attributes: equal for two documents whose elements, text and comments are the same.
    internal static string Skeleton(XamlDocument document) => Skeleton(document, 0, document.Text.Length, null);

    // The skeleton of a range of the text, without a part of it (an element cut out).
    private static string Skeleton(XamlDocument document, int from, int to, (int Start, int End)? cut)
    {
        var spans = document.Elements
            .SelectMany(e => e.Attributes)
            .Select(a => (Start: a.LeadingWhitespace.Start, End: a.Span.End))
            .Where(s => s.Start >= from && s.End <= to)
            .ToList();
        if (cut is { } c)
        {
            spans.RemoveAll(s => s.Start >= c.Start && s.End <= c.End);
            spans.Add(c);
        }

        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        var text = new StringBuilder(to - from);
        int at = from;
        foreach ((int start, int end) in spans)
        {
            if (start < at)
            {
                continue;
            }

            text.Append(document.Text, at, start - at);
            at = end;
        }

        text.Append(document.Text, at, to - at);
        return text.ToString();
    }

    private static bool IsMarkup(string? value) => value is not null && value.TrimStart().StartsWith('{') && !value.TrimStart().StartsWith("{}", StringComparison.Ordinal);

    private static bool InsideDeferred(XamlElement element)
    {
        for (XamlElement? e = element; e is not null; e = e.Parent)
        {
            if (Deferred.Contains(e.LocalName) || (e.IsPropertyElement && e.LocalName.EndsWith(".Resources", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    // The dependency property an attribute sets: Name on the object's type, or Owner.Name (attached) on the owner type
    // of the element's XAML namespace.
    private static DependencyProperty? Resolve(XamlElement element, string name, DependencyObject target)
    {
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        Type? owner = target.GetType();
        string property = name;
        if (dot >= 0)
        {
            owner = XamlReader.GetWpfSchemaContext().GetXamlType(new System.Xaml.Schema.XamlTypeName(element.NamespaceUri ?? string.Empty, name[..dot]))?.UnderlyingType;
            property = name[(dot + 1)..];
        }

        for (Type? t = owner; t is not null; t = t.BaseType)
        {
            if (t.GetField(property + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)?.GetValue(null) is DependencyProperty dp)
            {
                return dp.ReadOnly ? null : dp;
            }
        }

        return null;
    }

    // The value as XAML would set it: the property's own converter (Width's "Auto"), else its type's; strings and
    // objects take the text. A removed attribute clears the local value (UnsetValue).
    private static bool TryConvert(DependencyObject target, DependencyProperty property, string name, string? text, out object? value)
    {
        value = DependencyProperty.UnsetValue;
        if (text is null)
        {
            return true;
        }

        Type type = property.PropertyType;
        if (typeof(System.Windows.Media.ImageSource).IsAssignableFrom(type) || type == typeof(Uri) || type == typeof(System.Windows.Media.FontFamily))
        {
            // Resolved against the document's location by the loader (relative image paths, fonts): reload.
            return false;
        }

        if (type == typeof(string) || type == typeof(object))
        {
            value = text.StartsWith("{}", StringComparison.Ordinal) ? text[2..] : text;
            return true;
        }

        try
        {
            TypeConverter? converter = name.Contains('.', StringComparison.Ordinal) ? null : TypeDescriptor.GetProperties(target)[name]?.Converter;
            if (converter is null || !converter.CanConvertFrom(typeof(string)))
            {
                converter = TypeDescriptor.GetConverter(type);
            }

            if (!converter.CanConvertFrom(typeof(string)))
            {
                return false;
            }

            value = converter.ConvertFromString(null, CultureInfo.InvariantCulture, text);
            return value is null ? !type.IsValueType : type.IsInstanceOfType(value) && property.IsValidValue(value);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Whatever a converter throws (bad text, a file it cannot find), the full reload reports it as XAML would.
            return false;
        }
    }
}
