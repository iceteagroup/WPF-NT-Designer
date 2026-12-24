// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>A component and its new bounds (without margin), root coordinates.</summary>
/// <param name="Index">The element index in the loaded document.</param>
/// <param name="Bounds">The new bounds.</param>
public readonly record struct Placement(int Index, Rect Bounds);

/// <summary>The result of a command: the commit (null when nothing changed) and the element indexes to select after it.</summary>
/// <param name="Commit">The commit.</param>
/// <param name="Selection">The selection, as indexes in the new document.</param>
public sealed record CommandResult(ModelCommit? Commit, int[] Selection);

/// <summary>How a new element dropped without a size of its own is sized (Phase 16o).</summary>
public enum AddSizing
{
    /// <summary>It gets the toolbox item's default size.</summary>
    Sized,

    /// <summary>It is positioned but keeps its natural size, or the one its initializers give it: the placement writes no Width or Height.</summary>
    Auto,

    /// <summary>
    /// In a Grid it goes into the cell under the drop point and nothing else is written by the placement (its
    /// initializers decide its size and alignment); elsewhere it is <see cref="Sized"/>. Any sizing does this for an
    /// element whose initializers give it a size or an alignment (a GridSplitter).
    /// </summary>
    Cell,

    /// <summary>It gets the default size's width only, and keeps its natural height (a TextBox, ComboBox or Slider, as Visual Studio drops them).</summary>
    Width,

    /// <summary>It gets the default size's height only, and keeps its natural width (an upright ScrollBar).</summary>
    Height,
}

/// <summary>
/// The designer's gestures (move, resize, add, paste), carried out through the public API: placement adapters, parent
/// adapters and default initializers found by <see cref="FeatureHost"/>. Each gesture is one editing scope; each call
/// into a feature provider runs in a nested scope, so a failing provider's changes are reverted before the next
/// provider (finally the base behaviour) runs.
/// </summary>
public sealed partial class DesignCommands
{
    // The layout properties an initializer can give a new element as its own (Add).
    private static readonly string[] OwnLayout = ["HorizontalAlignment", "VerticalAlignment", "Width", "Height"];

    private readonly XamlModelService model;
    private readonly FeatureHost features;

    /// <summary>Initializes a new instance of the <see cref="DesignCommands"/> class.</summary>
    /// <param name="model">The document model.</param>
    /// <param name="features">The features.</param>
    public DesignCommands(XamlModelService model, FeatureHost features)
    {
        this.model = model ?? throw new ArgumentNullException(nameof(model));
        this.features = features ?? throw new ArgumentNullException(nameof(features));
    }

    /// <summary>Gets a value indicating whether an element can take a new child of a type.</summary>
    /// <param name="parent">The element.</param>
    /// <param name="childType">The child type.</param>
    /// <returns>True when it can.</returns>
    public bool CanParent(ModelItem parent, Type childType) =>
        features.Call<ParentAdapter, bool>(parent.ItemType, a => a.CanParent(parent, childType), () => false);

    /// <summary>Gets a value indicating whether an element has a parent adapter at all (is a container).</summary>
    /// <param name="item">The element.</param>
    /// <returns>True for containers.</returns>
    public bool IsContainer(ModelItem item) => features.Get<ParentAdapter>(item.ItemType).Count > 0;

    /// <summary>Gets a value indicating whether a container positions its children freely.</summary>
    /// <param name="panel">The container.</param>
    /// <returns>True for free-form placement.</returns>
    public bool IsFreeForm(ModelItem panel) =>
        features.Call<PlacementAdapter, bool>(panel.ItemType, a => a.IsFreeForm, () => false);

    /// <summary>Moves components, re-parenting them into <paramref name="target"/> when it can take them.</summary>
    /// <param name="moves">The components and their new bounds.</param>
    /// <param name="target">The new parent's index, or null to stay.</param>
    /// <returns>The result.</returns>
    public CommandResult Move(IReadOnlyList<Placement> moves, int? target)
    {
        ArgumentNullException.ThrowIfNull(moves);
        XamlModelItem[] items = [.. moves.Select(m => model.ItemAt(m.Index))];
        ModelItem? targetItem = target is int t ? model.ItemAt(t) : null;
        return Run(moves.Count == 1 ? $"Move {items[0].ItemType.Name}" : $"Move {moves.Count} elements", items, () =>
        {
            for (int m = 0; m < moves.Count; m++)
            {
                XamlModelItem item = items[m];
                Rect box = moves[m].Bounds;
                if (item.Inherited is not null)
                {
                    PlaceInherited(item, box, resize: false);
                    continue;
                }

                ModelItem oldParent = item.Parent ?? throw new InvalidOperationException("The root element cannot be moved.");
                ModelItem parent = targetItem is not null && targetItem != oldParent && CanParent(targetItem, item.ItemType) ? targetItem : oldParent;
                var center = new Point(box.X + (box.Width / 2), box.Y + (box.Height / 2));
                if (parent != oldParent)
                {
                    // Re-parent: the old panel's attached properties go, then the element's text moves.
                    ClearPlacement(oldParent, item);

                    Isolated<ParentAdapter, bool>(oldParent, a =>
                    {
                        a.RemoveParent(oldParent, parent, item);
                        return true;
                    }, () => true);
                    int index = Isolated<ParentAdapter, int>(parent, a => a.GetInsertionIndex(parent, null, center), () => parent.Content.Count);
                    Isolated<ParentAdapter, bool>(parent, a =>
                    {
                        a.Parent(parent, item, index);
                        return true;
                    }, () =>
                    {
                        parent.Content.Insert(index, item);
                        return true;
                    });
                }
                else if (!IsFreeForm(parent))
                {
                    // Flow panel: a move reorders.
                    int index = Isolated<ParentAdapter, int>(parent, a => a.GetInsertionIndex(parent, item, center), () => parent.Content.IndexOf(item));
                    parent.Content.Insert(index, item);
                    continue;
                }

                if (IsFreeForm(parent))
                {
                    Rect old = item.View?.Bounds ?? box;
                    bool resized = Math.Abs(box.Width - old.Width) > 0.5 || Math.Abs(box.Height - old.Height) > 0.5;
                    SetPosition(parent, new PlacementRequest(item, box, resized));
                }
            }
        });
    }

    /// <summary>
    /// Moves elements to a position in another (or the same) parent: the document outline's drag and drop, move up and
    /// down, promote and demote. The old parent's layout properties go; the element keeps its own properties.
    /// </summary>
    /// <param name="indexes">The elements, in their new order.</param>
    /// <param name="parentIndex">The new parent.</param>
    /// <param name="position">The position among the parent's children, counted without the moved elements.</param>
    /// <returns>The result, with the moved elements selected.</returns>
    public CommandResult Reparent(IReadOnlyList<int> indexes, int parentIndex, int position)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        XamlModelItem[] items = [.. indexes.Select(model.ItemAt)];
        XamlModelItem parent = model.ItemAt(parentIndex);
        foreach (XamlModelItem item in items)
        {
            if (item.Parent is null)
            {
                throw new InvalidOperationException("The root element cannot be moved.");
            }

            for (ModelItem? p = parent; p is not null; p = p.Parent)
            {
                if (p == item)
                {
                    throw new InvalidOperationException($"{item.ItemType.Name} cannot be moved into itself.");
                }
            }
        }

        if (items.FirstOrDefault(i => i.Inherited is not null) is { } inherited)
        {
            if (items.Length > 1 || inherited.Parent != parent)
            {
                throw new InvalidOperationException($"The inherited element '{inherited.Name}' cannot be moved to another parent.");
            }

            return Run($"Move {inherited.ItemType.Name}", items, () => SetChildIndex(inherited, position));
        }

        int insertAt = Math.Max(0, Math.Min(position, parent.Content.Count(c => !items.Contains(c))));
        CommandResult result = Run(items.Length == 1 ? $"Move {items[0].ItemType.Name}" : $"Move {items.Length} elements", items, () =>
        {
            for (int m = 0; m < items.Length; m++)
            {
                XamlModelItem item = items[m];
                ModelItem oldParent = item.Parent!;
                if (oldParent != parent)
                {
                    if (!CanParent(parent, item.ItemType))
                    {
                        throw new InvalidOperationException($"{parent.ItemType.Name} cannot take another child.");
                    }

                    ClearPlacement(oldParent, item);

                    Isolated<ParentAdapter, bool>(oldParent, a =>
                    {
                        a.RemoveParent(oldParent, parent, item);
                        return true;
                    }, () => true);
                }

                // The position among the children that stay, then the moved elements in order after it.
                ModelItem[] others = [.. parent.Content.Where(c => !items.Contains(c) || Array.IndexOf(items, c) < m)];
                int target = Math.Min(insertAt + m, others.Length);
                int index = target < others.Length ? parent.Content.IndexOf(others[target]) : parent.Content.Count;
                if (oldParent == parent && parent.Content.IndexOf(item) < index)
                {
                    index--;
                }

                if (oldParent != parent)
                {
                    Isolated<ParentAdapter, bool>(parent, a =>
                    {
                        a.Parent(parent, item, index);
                        return true;
                    }, () =>
                    {
                        parent.Content.Insert(index, item);
                        return true;
                    });
                }
                else
                {
                    parent.Content.Insert(index, item);
                }
            }
        });
        return result with { Selection = [.. items.Where(i => i.IsAttached).Select(i => i.Element.Index)] };
    }

    /// <summary>Resizes components (the root through its <c>Width</c>/<c>Height</c> or design-time size).</summary>
    /// <param name="moves">The components and their new bounds.</param>
    /// <returns>The result.</returns>
    public CommandResult Resize(IReadOnlyList<Placement> moves)
    {
        ArgumentNullException.ThrowIfNull(moves);
        XamlModelItem[] items = [.. moves.Select(m => model.ItemAt(m.Index))];
        return Run(moves.Count == 1 ? $"Resize {items[0].ItemType.Name}" : $"Resize {moves.Count} elements", items, () =>
        {
            for (int m = 0; m < moves.Count; m++)
            {
                XamlModelItem item = items[m];
                Rect box = moves[m].Bounds;
                if (item.Parent is not { } parent)
                {
                    ResizeRoot(item, box);
                    continue;
                }

                SetPosition(parent, new PlacementRequest(item, box, isResize: true));
            }
        });
    }

    /// <summary>Adds a new element of a type, with its default initializers, placed at a box.</summary>
    /// <param name="type">The element type.</param>
    /// <param name="parentIndex">The parent's index.</param>
    /// <param name="box">Where it goes; a zero size means <paramref name="defaultSize"/>.</param>
    /// <param name="defaultSize">The size of a new element dropped without a size.</param>
    /// <returns>The result.</returns>
    public CommandResult Add(Type type, int parentIndex, Rect box, Size defaultSize) => Add(type, parentIndex, box, defaultSize, null, place: true);

    /// <summary>
    /// Adds a new element of a type with its default initializers: at a child position (or where the parent's
    /// adapter puts the box's centre), placed at the box by the parent's placement adapter, or not placed at all
    /// (the caller sets its layout properties, for example Grid.Row, in the same undo step).
    /// </summary>
    /// <param name="type">The element type.</param>
    /// <param name="parentIndex">The parent's index.</param>
    /// <param name="box">Where it goes, when placed; a zero size means <paramref name="defaultSize"/>.</param>
    /// <param name="defaultSize">The size of a new element dropped without a size.</param>
    /// <param name="index">The position among the parent's children, or null for the adapter's choice.</param>
    /// <param name="place">Whether the parent's placement adapter positions it at <paramref name="box"/>.</param>
    /// <returns>The result.</returns>
    public CommandResult Add(Type type, int parentIndex, Rect box, Size defaultSize, int? index, bool place) =>
        Add(type, parentIndex, box, defaultSize, index, place, AddSizing.Sized);

    /// <summary>Adds a new element as <see cref="Add(Type, int, Rect, Size, int?, bool)"/> does, sized as the toolbox item says.</summary>
    /// <param name="type">The element type.</param>
    /// <param name="parentIndex">The parent's index.</param>
    /// <param name="box">Where it goes, when placed; a zero size means <paramref name="defaultSize"/> (or none, see <paramref name="sizing"/>).</param>
    /// <param name="defaultSize">The size of a new element dropped without a size.</param>
    /// <param name="index">The position among the parent's children, or null for the adapter's choice.</param>
    /// <param name="place">Whether the parent's placement adapter positions it at <paramref name="box"/>.</param>
    /// <param name="sizing">How an element dropped without a size is sized.</param>
    /// <returns>The result.</returns>
    public CommandResult Add(Type type, int parentIndex, Rect box, Size defaultSize, int? index, bool place, AddSizing sizing)
    {
        ArgumentNullException.ThrowIfNull(type);
        XamlModelItem parent = model.ItemAt(parentIndex);
        if (!CanParent(parent, type))
        {
            throw new InvalidOperationException($"{parent.ItemType.Name} cannot take another child.");
        }

        XamlModelItem? added = null;
        CommandResult result = Run($"Add {type.Name}", [], () =>
        {
            var item = (XamlModelItem)model.CreateItem(type, CreateOptions.None);
            var center = new Point(box.X + (box.Width / 2), box.Y + (box.Height / 2));
            int at = index is int explicitIndex
                ? Math.Clamp(explicitIndex, 0, parent.Content.Count)
                : Isolated<ParentAdapter, int>(parent, a => a.GetInsertionIndex(parent, null, center), () => parent.Content.Count);
            Isolated<ParentAdapter, bool>(parent, a =>
            {
                a.Parent(parent, item, at);
                return true;
            }, () =>
            {
                parent.Content.Insert(at, item);
                return true;
            });
            bool sized = box.Width > 0 && box.Height > 0;
            var bounds = new Rect(box.X, box.Y, box.Width > 0 ? box.Width : defaultSize.Width, box.Height > 0 ? box.Height : defaultSize.Height);
            features.CallAll<DefaultInitializer>(type, i => i.InitializeDefaults(item), Isolate, InitializerLevel(type));

            // The size and alignment the initializers gave the element (a GridSplitter's): its own, kept by a drop
            // without a size.
            (string Name, string Text)[] own = [.. OwnLayout
                .Where(name => item.Properties[name].IsSet && item.Properties[name].SourceText is not null)
                .Select(name => (name, item.Properties[name].SourceText!))];
            if (place && !sized && (sizing == AddSizing.Cell || own.Length > 0) && parent.ItemType.IsAssignableTo(typeof(System.Windows.Controls.Grid)))
            {
                // Only the cell: what the placement wrote besides the cell goes again, and the element keeps the size
                // and alignment its initializers gave it.
                SetPosition(parent, new PlacementRequest(item, bounds, isResize: false));
                foreach (string name in (string[])["Margin", .. OwnLayout])
                {
                    if (own.Any(o => o.Name == name))
                    {
                        item.Properties[name].SetValue(own.First(o => o.Name == name).Text);
                    }
                    else if (item.Properties[name].IsSet)
                    {
                        item.Properties[name].ClearValue();
                    }
                }

                added = item;
                return;
            }

            if (place)
            {
                SetPosition(parent, new PlacementRequest(item, bounds, isResize: true));
                foreach (string name in (string[])["Width", "Height"])
                {
                    if (!sized && own.Any(o => o.Name == name))
                    {
                        // A size the initializers gave the element is its own: the box gives only what they left.
                        item.Properties[name].SetValue(own.First(o => o.Name == name).Text);
                    }
                    else if (!sized && (sizing == AddSizing.Auto || (sizing == AddSizing.Width && name == "Height") || (sizing == AddSizing.Height && name == "Width"))
                        && !own.Any(o => o.Name is "Width" or "Height") && item.Properties[name].IsSet)
                    {
                        // Positioned only: the element keeps its natural size.
                        item.Properties[name].ClearValue();
                    }
                }
            }

            added = item;
        });
        return result with { Selection = added is { IsAttached: true } ? [added.Element.Index] : [] };
    }

    /// <summary>Adds an element written as markup (a control bound to data, Phase 9d), placed at a box.</summary>
    /// <param name="description">The undo description.</param>
    /// <param name="markup">The element's markup (one element; nested lines indented one level per depth).</param>
    /// <param name="parentIndex">The parent's index.</param>
    /// <param name="box">Where it goes; a zero size means <paramref name="defaultSize"/>.</param>
    /// <param name="defaultSize">The size of a new element dropped without a size.</param>
    /// <param name="before">Changes made in the same undo step before the insertion (for example a namespace declaration).</param>
    /// <returns>The result.</returns>
    public CommandResult AddMarkup(string description, string markup, int parentIndex, Rect box, Size defaultSize, Action? before = null)
    {
        ArgumentNullException.ThrowIfNull(markup);
        XamlModelItem parent = model.ItemAt(parentIndex);
        if (!CanParent(parent, typeof(UIElement)))
        {
            throw new InvalidOperationException($"{parent.ItemType.Name} cannot take another child.");
        }

        XamlModelItem? added = null;
        CommandResult result = Run(description, [], () =>
        {
            before?.Invoke();
            XamlModelItem target = parent;
            var center = new Point(box.X + (box.Width / 2), box.Y + (box.Height / 2));
            int index = Isolated<ParentAdapter, int>(target, a => a.GetInsertionIndex(target, null, center), () => target.Content.Count);
            XamlModelItem item = model.InsertMarkup(target, index, model.WithWpfPrefix(markup));
            var bounds = new Rect(box.X, box.Y, box.Width > 0 ? box.Width : defaultSize.Width, box.Height > 0 ? box.Height : defaultSize.Height);
            SetPosition(target, new PlacementRequest(item, bounds, isResize: true));
            added = item;
        });
        return result with { Selection = added is { IsAttached: true } ? [added.Element.Index] : [] };
    }

    /// <summary>
    /// Copies elements to bounds, as a move would place them (a drag with Ctrl held at the end; Phase 16l): each
    /// copy's markup goes into the target (or its original's parent) where a drop at its bounds would go, without the old
    /// parent's attached properties when the parent changes, placed at its bounds in a free-form parent. One step; the
    /// originals stay. The copies are selected.
    /// </summary>
    /// <param name="items">The markup of each copy, its original's index and the copy's bounds.</param>
    /// <param name="target">The new parent, or null for each original's own.</param>
    /// <returns>The result.</returns>
    public CommandResult CopyTo(IReadOnlyList<(string Markup, int Original, Rect Bounds)> items, int? target)
    {
        ArgumentNullException.ThrowIfNull(items);
        ModelItem? targetItem = target is int t ? model.ItemAt(t) : null;
        (string Markup, ModelItem OldParent, Rect Bounds)[] copies = [.. items.Select(i => (i.Markup, model.ItemAt(i.Original).Parent ?? throw new InvalidOperationException("The root element cannot be copied."), i.Bounds))];
        var pasted = new List<XamlModelItem>();
        HashSet<string> names = DocumentNames();
        CommandResult result = Run(copies.Length == 1 ? "Copy" : $"Copy {copies.Length} elements", [], () =>
        {
            foreach ((string markup, ModelItem oldParent, Rect box) in copies)
            {
                // Into the target, else the original's parent; refused, as Paste is, when that cannot take another child
                // (a Border that has one already), never written where the document would not load.
                ModelItem parent = targetItem ?? oldParent;
                if (!CanParent(parent, typeof(UIElement)))
                {
                    throw new InvalidOperationException($"{parent.ItemType.Name} cannot take another child.");
                }

                var center = new Point(box.X + (box.Width / 2), box.Y + (box.Height / 2));
                int index = Isolated<ParentAdapter, int>(parent, a => a.GetInsertionIndex(parent, null, center), () => parent.Content.Count);
                XamlModelItem item = model.InsertMarkup((XamlModelItem)parent, index, UniqueNames(markup, names));
                if (parent != oldParent)
                {
                    ClearPlacement(oldParent, item);
                }

                if (IsFreeForm(parent))
                {
                    SetPosition(parent, new PlacementRequest(item, box, isResize: false));
                }

                pasted.Add(item);
            }
        });
        return result with { Selection = [.. pasted.Where(i => i.IsAttached).Select(i => i.Element.Index)] };
    }

    // The names (x:Name, Name) used in the document.
    private HashSet<string> DocumentNames() =>
        new(model.Document.Elements.SelectMany(e => e.Attributes).Where(a => IsNameAttribute(a.Name)).Select(a => a.Value), StringComparer.Ordinal);

    private bool IsNameAttribute(string attribute) =>
        attribute == "Name" || (model.XamlPrefix is { } x && attribute == $"{x}:Name");

    /// <summary>
    /// Gives every name in copied markup (x:Name or Name, on the copy and inside it) a name the document does not use yet
    /// (Phase 16l): its letters and the first free number, as Visual Studio numbers new elements (<c>ok</c> →
    /// <c>ok1</c>, <c>ok1</c> → <c>ok2</c>); a name the document does not use yet is kept. The names given are added to
    /// <paramref name="used"/>, so several copies in one step get different names.
    /// </summary>
    private string UniqueNames(string markup, HashSet<string> used) =>
        System.Text.RegularExpressions.Regex.Replace(markup, @"(?<=<[^<>]*\s)([A-Za-z_][\w.-]*:)?Name(\s*=\s*)([""'])([^""']*)\3", m =>
        {
            string attribute = m.Groups[1].Value + "Name";
            string name = m.Groups[4].Value;
            if (!IsNameAttribute(attribute) || name.Length == 0 || name.StartsWith('{'))
            {
                return m.Value;
            }

            if (used.Add(name))
            {
                return m.Value; // not used here yet (copied from another document): kept
            }

            string stem = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            int n = 1;
            string next = stem.Length == 0 ? name : $"{stem}{n}";
            while (used.Contains(next))
            {
                next = $"{(stem.Length == 0 ? name + "_" : stem)}{++n}";
            }

            used.Add(next);
            return $"{attribute}{m.Groups[2].Value}{m.Groups[3].Value}{next}{m.Groups[3].Value}";
        });

    /// <summary>Pastes copied markup into a container; free-form containers place each copy 10 units further.</summary>
    /// <param name="items">The markup and where the original was.</param>
    /// <param name="containerIndex">The container's index.</param>
    /// <returns>The result.</returns>
    public CommandResult Paste(IReadOnlyList<(string Markup, Rect? Bounds)> items, int containerIndex)
    {
        ArgumentNullException.ThrowIfNull(items);
        XamlModelItem parent = model.ItemAt(containerIndex);
        if (!CanParent(parent, typeof(UIElement)))
        {
            throw new InvalidOperationException($"{parent.ItemType.Name} cannot take another child.");
        }

        var pasted = new List<XamlModelItem>();
        HashSet<string> names = DocumentNames();
        CommandResult result = Run("Paste", [], () =>
        {
            bool free = IsFreeForm(parent);
            foreach ((string markup, Rect? bounds) in items)
            {
                XamlModelItem item = model.InsertMarkup(parent, parent.Content.Count, UniqueNames(markup, names));
                ClearForeignLayout(parent, item);
                if (free && bounds is Rect b)
                {
                    if (!Offset(parent, item, 10))
                    {
                        SetPosition(parent, new PlacementRequest(item, new Rect(b.X + 10, b.Y + 10, b.Width, b.Height), isResize: false));
                    }
                }

                pasted.Add(item);
            }
        });
        return result with { Selection = [.. pasted.Where(i => i.IsAttached).Select(i => i.Element.Index)] };
    }

    /// <summary>
    /// Offsets a pasted copy that a Grid stretches (no Width and a stretch alignment in either direction) by moving its
    /// margin, so it stays stretched instead of getting a fixed size and Left/Top alignment: the near margin grows and
    /// the far one shrinks, keeping its size; the other attributes stay as copied.
    /// </summary>
    /// <returns>Whether the copy was offset this way.</returns>
    private bool Offset(ModelItem parent, ModelItem item, double by)
    {
        if (!parent.ItemType.IsAssignableTo(typeof(Grid)) || !IsFreeForm(parent))
        {
            return false;
        }

        static bool Stretched(ModelProperty alignment, ModelProperty size) =>
            !size.IsSet && alignment.SourceText is null or "Stretch";

        ModelProperty marginProperty = item.Properties["Margin"];
        string? text = marginProperty.SourceText;
        if (!(Stretched(item.Properties["HorizontalAlignment"], item.Properties["Width"]) || Stretched(item.Properties["VerticalAlignment"], item.Properties["Height"]))
            || (text is not null && (text.TrimStart().StartsWith('{') || ParseMargin(text) is null)))
        {
            return false;
        }

        double[] m = text is null ? [0, 0, 0, 0] : ParseMargin(text)!;
        (double near, double far) Shift(double near, double far, string? alignment) => alignment switch
        {
            "Left" or "Top" => (near + by, far),
            "Right" or "Bottom" => (near, far - by),
            "Center" => (near + by, far - by),
            _ => (near + by, far - by),
        };
        (m[0], m[2]) = Shift(m[0], m[2], item.Properties["HorizontalAlignment"].SourceText);
        (m[1], m[3]) = Shift(m[1], m[3], item.Properties["VerticalAlignment"].SourceText);
        marginProperty.SetValue(m.All(v => v == m[0]) ? Format(m[0]) : string.Join(',', m.Select(Format)));
        return true;
    }

    // The layout panels' attached properties (Canvas, Grid, DockPanel) that a copy brings from its old parent: only the
    // new parent's own stay.
    /// <summary>
    /// The types whose initializers a new element gets: all of them for WPF NT's own controls; for a project or vendor
    /// control only those registered below WPF NT's base class, so a <c>Badge : Border</c> keeps its constructor's
    /// defaults instead of getting Border's toolbox ones (as in Visual Studio).
    /// </summary>
    private static Func<Type, bool>? InitializerLevel(Type type) =>
        IsFrameworkType(type) ? null : t => t == type || !IsFrameworkType(t);

    private static bool IsFrameworkType(Type type) =>
        type.Assembly == typeof(FrameworkElement).Assembly || type.Assembly == typeof(UIElement).Assembly || type.Assembly == typeof(DependencyObject).Assembly;

    private static readonly PropertyIdentifier[] PanelLayout =
    [
        PropertyIdentifier.Attached(typeof(Canvas), "Left"), PropertyIdentifier.Attached(typeof(Canvas), "Top"),
        PropertyIdentifier.Attached(typeof(Canvas), "Right"), PropertyIdentifier.Attached(typeof(Canvas), "Bottom"),
        PropertyIdentifier.Attached(typeof(Grid), "Row"), PropertyIdentifier.Attached(typeof(Grid), "Column"),
        PropertyIdentifier.Attached(typeof(Grid), "RowSpan"), PropertyIdentifier.Attached(typeof(Grid), "ColumnSpan"),
        PropertyIdentifier.Attached(typeof(DockPanel), "Dock"),
    ];

    private void ClearForeignLayout(ModelItem parent, ModelItem item)
    {
        PropertyIdentifier[] owned = Isolated<PlacementAdapter, PropertyIdentifier[]>(parent, a => [.. a.GetAttachedProperties(parent)], () => []);
        bool dock = parent.ItemType.IsAssignableTo(typeof(DockPanel));
        foreach (PropertyIdentifier layout in PanelLayout)
        {
            if (!owned.Contains(layout) && !(dock && layout.DeclaringType == typeof(DockPanel)) && item.Properties.Find(layout) is { IsSet: true } property)
            {
                property.ClearValue();
            }
        }
    }

    private CommandResult Run(string description, XamlModelItem[] select, Action change)
    {
        ModelCommit? commit = null;
        void OnCommit(ModelCommit c) => commit = c;
        model.Committed += OnCommit;
        try
        {
            using ModelEditingScope scope = model.BeginEdit(description);
            change();
            scope.Complete();
        }
        finally
        {
            model.Committed -= OnCommit;
        }

        return new CommandResult(commit, [.. select.Where(i => i.IsAttached).Select(i => i.Element.Index)]);
    }

    private void SetPosition(ModelItem parent, PlacementRequest request)
    {
        if (request.Item is XamlModelItem { Inherited: not null } inherited)
        {
            PlaceInherited(inherited, request.Bounds, request.IsResize);
            return;
        }

        Isolated<PlacementAdapter, bool>(parent, a =>
        {
            a.SetPosition(parent, request);
            return true;
        }, () => true);
    }

    private TResult Isolated<TFeature, TResult>(ModelItem item, Func<TFeature, TResult> call, Func<TResult> fallback)
        where TFeature : FeatureProvider => features.Call(item.ItemType, call, fallback, Isolate);

    // Runs a provider call in a nested scope: its changes are reverted when it throws.
    private TResult Isolate<TResult>(Func<TResult> call)
    {
        using ModelEditingScope scope = model.BeginEdit("Extension");
        TResult result = call();
        scope.Complete();
        return result;
    }

    private void ResizeRoot(XamlModelItem root, Rect box)
    {
        // The root: its Width/Height, or the design-time size when that is what it uses.
        XamlElement element = root.Element;
        string? design = element.Attributes.FirstOrDefault(a => a.Name.EndsWith(":DesignWidth", StringComparison.Ordinal)
            && model.Document.Root.Attributes.Any(x => x.Name == "xmlns:" + a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)] && x.Value == XamlLoader.DesignNamespace))?.Name;
        string prefix = design is not null && element.Attribute("Width") is null ? design[..design.IndexOf(':', StringComparison.Ordinal)] + ":Design" : string.Empty;
        root.SetAttributeText(prefix + "Width", Format(box.Width));
        root.SetAttributeText(prefix + "Height", Format(box.Height));
    }

    private static string Format(double value) => (Math.Round(value) + 0d).ToString("0", CultureInfo.InvariantCulture); // + 0d: -0 is written 0
}
