// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using WpfNT.Designer.Core.Editing;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.Editing;

/// <summary>The outcome of a change: the text before and after, and the selection afterwards.</summary>
/// <param name="OldText">The text before.</param>
/// <param name="NewText">The text after.</param>
/// <param name="Selection">The element indexes to select afterwards.</param>
/// <param name="Linked">
/// The change of another file that belongs to this step and must be made with it (an undo or redo of a step linked with
/// <see cref="DocumentEditor.LinkLastStep"/>), or null.
/// </param>
internal sealed record EditResult(string OldText, string NewText, IReadOnlyList<int> Selection, FileChange? Linked = null)
{
    /// <summary>Gets the span (start, length) of the one element a deletion removed, in the text before, or null (Phase 16h).</summary>
    public (int Start, int Length)? Removed { get; init; }
}

/// <summary>
/// A change of another file made together with a designer step (Phase 16g): App.xaml or a resource dictionary
/// of a resource defined there, or the code-behind of a new event handler. The file's whole text before and after, so
/// undo and redo can tell whether the file still is as the step left it.
/// </summary>
/// <param name="Path">The file's full path.</param>
/// <param name="Before">Its text before the change.</param>
/// <param name="After">Its text after the change.</param>
/// <param name="AffectsRendering">Whether the surface host must reload to see it (App.xaml and dictionaries).</param>
internal sealed record FileChange(string Path, string Before, string After, bool AffectsRendering)
{
    /// <summary>Gets the change that reverts this one.</summary>
    public FileChange Inverse => this with { Before = After, After = Before };
}

/// <summary>A change the designer refuses, with a message for people.</summary>
internal class EditException(string message) : Exception(message);

/// <summary>An edit that would replace what the user wrote and needs the user's confirmation first (Phase 16r).</summary>
internal sealed class ConfirmationRequiredException(string message) : EditException(message);

/// <summary>
/// The server's state of one XAML document (the server owns state and decisions): the lossless model, the layout
/// reported by the surface host, the selection, drag sessions, the clipboard and undo/redo. Every change is one
/// transaction of minimal text edits (<see cref="XamlEditor"/>) and one undo step. Elements are identified by their
/// index in document order (component id <c>e&lt;index&gt;</c>); while a transaction moves elements, a temporary
/// marker attribute finds them again, and it is removed before the transaction ends.
/// </summary>
internal sealed class DocumentEditor
{
    private const string Marker = "__designer_mark";
    private const string WpfNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const int MaxUndo = 200;

    private readonly Stack<UndoStep> undo = new();
    private readonly Stack<UndoStep> redo = new();
    private readonly Dictionary<string, DragSession> drags = [];
    private List<int> selection = [];
    private int nextDrag = 1;

    public DocumentEditor(string path, XamlDocument model)
    {
        Path = path;
        Model = model;
        SavedText = model.Text;
    }

    public string Path { get; }

    public XamlDocument Model { get; private set; }

    public LayoutSnapshot Layout { get; private set; } = new([]);

    public string SavedText { get; private set; }

    public bool IsDirty => Model.Text != SavedText;

    public IReadOnlyList<int> Selection => selection;

    public bool CanUndo => undo.Count > 0;

    public bool CanRedo => redo.Count > 0;

    /// <summary>Runs edits in the surface host; set by the session when the document opens.</summary>
    public Func<HostEdit, Task<HostResponse>>? Host { get; set; }

    /// <summary>Gets a value indicating whether the last host edit changed the live view without changing the source.</summary>
    public bool LastViewChanged { get; private set; }

    /// <summary>Gets the extension failures of the last host edit (already handled by fallbacks).</summary>
    public HostDiagnostic[] LastFailures { get; private set; } = [];

    /// <summary>The elements copied last (shared by the documents of a session).</summary>
    public List<ClipboardItem>? Clipboard { get; set; }

    public void SetLayout(IEnumerable<HostElementLayout> elements, IReadOnlyList<HostInheritedElement>? inherited = null)
    {
        XamlDocument previous = Model;
        Model = Model.WithInherited([.. (inherited ?? []).Select(e => new InheritedElement(e.Name, e.TypeName, e.NamespaceUri, e.IsReadOnly, e.DeclaringClass) { Declaration = e.Declaration })]);
        if (Model != previous)
        {
            selection = KeepInherited(previous, selection);
        }

        Layout = new LayoutSnapshot(elements);
        selection = [.. selection.Where(i => Layout[i] is not null)];
    }

    public Glyph[] Glyphs() => GlyphBuilder.Build(Layout, selection, IsLocked, i => InheritedBy(i) is not null);

    /// <summary>
    /// Whether an element is locked (Phase 16m): it or an ancestor sets <c>d:IsLocked="True"</c>. A locked element can be
    /// selected but not moved, resized, rearranged or deleted.
    /// </summary>
    public bool IsLocked(int index) =>
        index >= 0 && index < Model.Elements.Count
        && (XamlLoader.IsDesignFlagInherited(Model.Elements[index], "IsLocked") || InheritedBy(index)?.IsReadOnly == true);

    /// <summary>The element of the base class that an element stands for (visual inheritance), or null.</summary>
    public InheritedElement? InheritedBy(int index) => index >= 0 && index < Model.Elements.Count ? Model.InheritedBy(Model.Elements[index]) : null;

    // The inherited elements that the text does not mention come after its last one, so their indexes move with every
    // element the text gets or loses: selected ones are found by their name.
    private List<int> KeepInherited(XamlDocument previous, IEnumerable<int> indexes)
    {
        var kept = new List<int>();
        foreach (int index in indexes)
        {
            if (index < previous.Elements.Count && previous.Elements[index].IsUnwritten)
            {
                if (InheritedIndex(InheritedElements.NameOf(previous.Elements[index])) is int found)
                {
                    kept.Add(found);
                }
            }
            else if (index < Model.WrittenElements.Count)
            {
                kept.Add(index);
            }
        }

        return kept;
    }

    private int? InheritedIndex(string? name) =>
        name is null || Model.Inherited.Count == 0 ? null : Model.Elements.FirstOrDefault(e => Model.InheritedBy(e)?.Name == name)?.Index;

    // The base class places its elements: they cannot be taken out of it.
    private void RefuseInherited(IEnumerable<int> indexes, string what)
    {
        if (indexes.Select(InheritedBy).FirstOrDefault(e => e is not null) is { } inherited)
        {
            throw new EditException($"'{inherited.Name}' is inherited from {inherited.DeclaringClass} and cannot be {what}.");
        }
    }

    // Refuses a change of locked elements, naming the first one.
    private void RefuseLocked(IEnumerable<int> indexes, string what)
    {
        indexes = [.. indexes];
        if (indexes.Select(InheritedBy).FirstOrDefault(e => e?.IsReadOnly == true) is { } hidden)
        {
            throw new EditException($"'{hidden.Name}' is private in {hidden.DeclaringClass} and cannot be {what}.");
        }

        if (indexes.FirstOrDefault(IsLocked, -1) is int locked and >= 0)
        {
            XamlElement element = Model.Elements[locked];
            string? name = element.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Name", StringComparison.Ordinal) || a.Name == "Name")?.Value;
            throw new EditException($"{element.Name}{(string.IsNullOrEmpty(name) ? string.Empty : $" '{name}'")} is locked and cannot be {what}: unlock it in the Document Outline first.");
        }
    }

    public int? HitTest(double x, double y) => Layout.HitTest(x, y)?.Index;

    /// <summary>Every element under a point, topmost first (Phase 16l).</summary>
    public int[] HitStack(double x, double y) => [.. Layout.HitStack(x, y).Select(e => e.Index)];

    /// <summary>Replaces the selection; the primary one first. Returns false when nothing changed.</summary>
    public bool Select(IEnumerable<int> indexes, int? primary)
    {
        var next = indexes.Where(i => Layout[i] is not null).Distinct().ToList();
        if (primary is int p && next.Remove(p))
        {
            next.Insert(0, p);
        }

        if (next.SequenceEqual(selection))
        {
            return false;
        }

        selection = next;
        return true;
    }

    // ---------------------------------------------------------------- outline

    /// <summary>
    /// The components on the surface as a tree: object elements with a layout, parents before children. In a template
    /// scope (Phase 15g) the template's parts follow the control they belong to.
    /// </summary>
    public OutlineNode[] Outline()
    {
        var nodes = new List<OutlineNode>();
        var parts = new List<OutlineNode>();
        foreach (XamlElement element in Model.Elements)
        {
            if (element.IsPropertyElement || Layout[element.Index] is not { } layout)
            {
                continue;
            }

            XamlElement? parent = element.Parent;
            while (parent is not null && (parent.IsPropertyElement || Layout[parent.Index] is null))
            {
                parent = parent.Parent;
            }

            if (layout.TemplateOf is not null)
            {
                parent = layout.ParentIndex >= 0 && layout.ParentIndex < Model.Elements.Count ? Model.Elements[layout.ParentIndex] : null;
            }

            InheritedElement? inherited = Model.InheritedBy(element);
            if (inherited is not null)
            {
                // Where the base class has it, which the document does not say.
                parent = layout.ParentIndex >= 0 && layout.ParentIndex < Model.Elements.Count ? Model.Elements[layout.ParentIndex] : null;
            }

            // The rows, columns and cells of an inherited Grid are the base class's: not in the document.
            bool grid = layout.Container == HostContainerKind.Grid && inherited is null;
            string? name = element.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Name", StringComparison.Ordinal) && IsXamlPrefix(a.Name))?.Value
                ?? element.Attribute("Name")?.Value;
            nodes.Add(new OutlineNode
            {
                ComponentId = ComponentIds.Of(element.Index),
                ParentId = parent is null ? null : ComponentIds.Of(parent.Index),
                TypeName = element.Name,
                Name = string.IsNullOrEmpty(name) ? null : name,
                Bounds = Layout[element.Index] is { } box ? new Rect { X = box.X, Y = box.Y, Width = box.Width, Height = box.Height } : null,
                IsTabStop = Layout[element.Index]?.IsTabStop == true,
                AcceptsChildren = Layout[element.Index]?.AcceptsChildren == true,
                IsControl = Layout[element.Index]?.IsControl == true ? true : null,
                IsScrollViewer = Layout[element.Index]?.IsScrollViewer == true ? true : null,
                SourceStart = element.IsUnwritten ? null : element.Span.Start,
                SourceLength = element.IsUnwritten ? null : element.Span.Length,
                IsInherited = inherited is null ? null : true,
                IsReadOnly = inherited?.IsReadOnly == true ? true : null,
                Columns = grid ? layout.Columns : null,
                Rows = grid ? layout.Rows : null,
                ColumnSizes = grid ? TrackSizes(element, "ColumnDefinitions", "Width") : null,
                RowSizes = grid ? TrackSizes(element, "RowDefinitions", "Height") : null,
                TabIndex = int.TryParse(element.Attribute("TabIndex")?.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int tab) ? tab : null,
                TemplateOf = layout.TemplateOf is int scope ? ComponentIds.Of(scope) : null,
                IsHidden = XamlLoader.IsDesignFlagSet(element, "IsHidden") ? true : null,
                IsLocked = XamlLoader.IsDesignFlagSet(element, "IsLocked") ? true : null,
                AdditionalTemplates = layout.AdditionalTemplates is { Length: > 0 } templates ? templates : null,
                DefaultEvent = layout.DefaultEvent,
                GridCell = parent is not null && inherited is null && layout.TemplateOf is null && Layout[parent.Index]?.Container == HostContainerKind.Grid ? CellOf(element) : null,
            });
            if (layout.TemplateOf is not null)
            {
                parts.Add(nodes[^1]);
                nodes.RemoveAt(nodes.Count - 1);
            }
        }

        if (Model.Inherited.Count > 0)
        {
            // Parents before children, which the indexes of inherited elements do not give.
            nodes = [.. nodes.OrderBy(n => Layout[ComponentIds.Parse(n.ComponentId)]!.Order ?? int.MaxValue)];
        }

        if (parts.Count > 0 && nodes.FindIndex(n => n.ComponentId == parts[0].TemplateOf) is int control and >= 0)
        {
            nodes.InsertRange(control + 1, parts);
        }

        return [.. nodes];
    }

    // A Grid child's cell as written (Phase 16m): unset or unreadable row and column are 0, spans 1.
    private static GridCell CellOf(XamlElement element)
    {
        int Read(string name, int fallback, int min) =>
            int.TryParse(element.Attribute(name)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? Math.Max(min, v) : fallback;
        return new GridCell { Row = Read("Grid.Row", 0, 0), Column = Read("Grid.Column", 0, 0), RowSpan = Read("Grid.RowSpan", 1, 1), ColumnSpan = Read("Grid.ColumnSpan", 1, 1) };
    }

    // A Grid's track sizes as written (Phase 15a): "*" for a definition without a size; empty without definitions.
    private static string[] TrackSizes(XamlElement grid, string collection, string size) =>
        [.. grid.Elements
            .Where(e => e.IsPropertyElement && e.LocalName.EndsWith("." + collection, StringComparison.Ordinal))
            .SelectMany(e => e.Elements)
            .Select(d => d.Attribute(size)?.Value.Trim() is { Length: > 0 } text ? text : "*")];

    private bool IsXamlPrefix(string attributeName)
    {
        string prefix = attributeName[..attributeName.IndexOf(':', StringComparison.Ordinal)];
        return Model.Root.Attributes.Any(a => a.Name == $"xmlns:{prefix}" && a.Value == "http://schemas.microsoft.com/winfx/2006/xaml");
    }

    // ---------------------------------------------------------------- drags

    public DragPackage BeginDrag(DragKind kind, string? handle, IReadOnlyList<int> components, Point pointer, DesignerOptions? options = null, string? toolboxItemId = null)
    {
        // An inline (a Hyperlink; Phase 16r) is dropped into text: only the inline hosts are targets.
        bool inline = kind == DragKind.Create && toolboxItemId is not null && Toolbox.Find(toolboxItemId)?.IsInline == true;
        options ??= DesignerSettings.Defaults;
        int[] dragged = kind == DragKind.Create ? [] : [.. components.Where(i => Layout[i] is not null)];
        if (kind != DragKind.Create && dragged.Length == 0)
        {
            throw new EditException("Nothing to drag: the components are not on the surface.");
        }

        if (kind == DragKind.Move && dragged.Any(i => Layout[i]!.ParentIndex < 0))
        {
            throw new EditException("The root element cannot be moved.");
        }

        HostElementLayout? anchor = dragged.Length > 0 ? Layout[dragged[0]] : null;
        int container = anchor is not null && anchor.ParentIndex >= 0
            ? anchor.ParentIndex
            : Layout.ContainerAt(pointer.X, pointer.Y, dragged)?.Index ?? Layout.Root?.Index ?? 0;
        if (kind == DragKind.Resize && anchor is not null && anchor.ParentIndex < 0)
        {
            container = anchor.Index; // resizing the root: snap to nothing but itself
        }

        string id = $"drag{nextDrag++}";
        drags[id] = new DragSession(kind, handle, dragged);
        double left = dragged.Length == 0 ? pointer.X : dragged.Min(i => Layout[i]!.X);
        double top = dragged.Length == 0 ? pointer.Y : dragged.Min(i => Layout[i]!.Y);
        // A new element's preview has the toolbox item's default size: the client draws it as a ghost.
        Toolbox.Item? created = kind == DragKind.Create && toolboxItemId is not null ? Toolbox.Find(toolboxItemId) : null;
        double right = dragged.Length == 0 ? pointer.X + (created?.Width ?? 0) : dragged.Max(i => Layout[i]!.X + Layout[i]!.Width);
        double bottom = dragged.Length == 0 ? pointer.Y + (created?.Height ?? 0) : dragged.Max(i => Layout[i]!.Y + Layout[i]!.Height);
        string[] handles = anchor is null ? [] : anchor.ParentIndex < 0
            ? [.. GlyphBuilder.RootHandles]
            : [.. GlyphBuilder.Handles.Select(h => h.Name)];

        return new DragPackage
        {
            SessionId = id,
            Preview = new DragPreview { FrameSeq = 0, Bounds = new Rect { X = left, Y = top, Width = right - left, Height = bottom - top } },
            SnapLines = !options.SnapToSnapLines || (kind == DragKind.Resize && anchor?.ParentIndex < 0) ? [] : [.. SnapLineBuilder.Build(Layout, dragged, container), .. SnapLineBuilder.BuildUser(DocumentSnapLines.Get(Model))],
            Grid = new GridSettings { Size = options.GridSize, SnapToGrid = options.SnapToGrid },
            DropTargets = [.. Layout.Elements
                .Where(e => (inline ? e.AcceptsInlines : e.Container != HostContainerKind.None) && !dragged.Any(d => Layout.IsWithin(e.Index, d)))
                .OrderBy(e => e.Index)
                .Select(e => new DropTarget
                {
                    ComponentId = ComponentIds.Of(e.Index),
                    Bounds = new Rect { X = e.X, Y = e.Y, Width = e.Width, Height = e.Height },
                    AcceptsChildren = inline ? e.AcceptsInlines : e.AcceptsChildren || (dragged.Length > 0 && dragged.All(d => Layout[d]!.ParentIndex == e.Index)),
                })],
            // A locked element (Phase 16m) still gets a package: the client keeps it where it is and commits nothing.
            // MinWidth/MaxWidth and MinHeight/MaxHeight of the resized element limit the resize (Phase 16l).
            Constraints = new DragConstraints
            {
                MinSize = anchor is null ? new Size { Width = 1, Height = 1 } : SizeLimits(anchor.Index).Min,
                MaxSize = anchor is null ? null : SizeLimits(anchor.Index).Max,
                Locked = dragged.Any(IsLocked),
                ResizeHandles = handles,
            },
            // The primary component's text baseline, from the top of the preview bounds (Phase 16b).
            Baseline = anchor?.Baseline is double baseline ? Math.Round(anchor.Y - top + baseline, 2) : null,
        };
    }

    /// <summary>
    /// An element's size limits (Phase 16l): its MinWidth and MinHeight (at least 1), and its MaxWidth and MaxHeight
    /// when either is set, the other side <see cref="double.MaxValue"/>.
    /// </summary>
    public (Size Min, Size? Max) SizeLimits(int index)
    {
        HostElementLayout? e = Layout[index];
        var min = new Size { Width = Math.Max(1, e?.MinWidth ?? 0), Height = Math.Max(1, e?.MinHeight ?? 0) };
        Size? max = e is { MaxWidth: null, MaxHeight: null } or null ? null : new Size { Width = e.MaxWidth ?? double.MaxValue, Height = e.MaxHeight ?? double.MaxValue };
        return (min, max);
    }

    public void CancelDrag(string sessionId) => drags.Remove(sessionId);

    public bool HasDrag(string sessionId) => drags.ContainsKey(sessionId);

    public async Task<EditResult?> CommitDragAsync(string sessionId, IReadOnlyList<ComponentBounds> bounds, string? targetParentId, bool copy = false)
    {
        if (!drags.Remove(sessionId, out DragSession? session))
        {
            throw new EditException($"Unknown drag session '{sessionId}'.");
        }

        var moves = new List<(int Index, (double X, double Y, double W, double H) Box)>();
        foreach (ComponentBounds b in bounds)
        {
            int index = ComponentIds.Parse(b.ComponentId);
            if (!session.Components.Contains(index))
            {
                throw new EditException($"{b.ComponentId} is not part of drag session '{sessionId}'.");
            }

            if (!double.IsFinite(b.Bounds.X) || !double.IsFinite(b.Bounds.Y) || !(b.Bounds.Width > 0) || !(b.Bounds.Height > 0) || !double.IsFinite(b.Bounds.Width) || !double.IsFinite(b.Bounds.Height))
            {
                throw new EditException("Bounds must be finite with a positive size.");
            }

            moves.Add((index, (b.Bounds.X, b.Bounds.Y, b.Bounds.Width, b.Bounds.Height)));
        }

        if (copy && session.Kind != DragKind.Move)
        {
            throw new EditException("Only a move can copy.");
        }

        if (!copy)
        {
            RefuseLocked(moves.Select(m => m.Index), session.Kind == DragKind.Resize ? "resized" : "moved");
        }

        if (session.Kind == DragKind.Resize)
        {
            // The element's MinWidth, MaxWidth, MinHeight and MaxHeight limit a resize (Phase 16l), as the client clamps.
            foreach ((int index, (double X, double Y, double W, double H) box) in moves)
            {
                (Size min, Size? max) = SizeLimits(index);
                if (box.W < min.Width - 0.5 || box.H < min.Height - 0.5 || (max is { } m && (box.W > m.Width + 0.5 || box.H > m.Height + 0.5)))
                {
                    throw new EditException($"{Layout[index]!.TypeName} cannot be resized beyond its MinWidth, MinHeight, MaxWidth or MaxHeight.");
                }
            }
        }

        int? target = targetParentId is null ? null : ComponentIds.Parse(targetParentId);
        if (target is int t && (Layout[t] is not { Container: not HostContainerKind.None } || (!copy && moves.Any(m => Layout.IsWithin(t, m.Index)))))
        {
            throw new EditException($"{targetParentId} cannot contain the dragged components.");
        }

        if (copy)
        {
            // Ctrl held at the end of a move (Phase 16l): copies at the new bounds, through the clipboard's markup
            // (as Copy takes it) and a paste in one step; the user's clipboard is left alone, the originals stay.
            if (target is int into && Layout[into] is { AcceptsChildren: false })
            {
                throw new EditException($"{Layout[into]!.TypeName} cannot take another child.");
            }

            // As Copy does, an element inside another dragged one goes with it, not as a copy of its own.
            int[] top = TopLevel(moves.Select(m => m.Index));
            var copies = moves.Where(m => top.Contains(m.Index)).ToList();
            List<ClipboardItem> items = ClipboardItems(copies.Select(m => m.Index));
            return await RunAsync(new HostEdit
            {
                Kind = HostEditKind.CopyTo,
                Indexes = [.. copies.Select(m => m.Index)],
                Paste = [.. copies.Select((m, i) => new HostPasteItem(items[i].Markup, [m.Box.X, m.Box.Y, m.Box.W, m.Box.H]))],
                Target = target,
            });
        }

        return await RunAsync(new HostEdit
        {
            Kind = session.Kind == DragKind.Resize ? HostEditKind.Resize : HostEditKind.Move,
            Items = [.. moves.Select(m => new HostPlacement(m.Index, m.Box.X, m.Box.Y, m.Box.W, m.Box.H))],
            Target = target,
        });
    }

    // ---------------------------------------------------------------- operations

    public Task<EditResult?> AddAsync(string toolboxItemId, int parentIndex, (double X, double Y, double W, double H) box) =>
        AddAsync(toolboxItemId, parentIndex, box, null, place: true, []);

    /// <summary>
    /// Adds a toolbox item: at a child position or where the box falls, placed at the box or (with
    /// <paramref name="place"/> false) left for <paramref name="values"/> to place, which are written in the same undo step.
    /// </summary>
    public Task<EditResult?> AddAsync(string toolboxItemId, int parentIndex, (double X, double Y, double W, double H) box, int? index, bool place, HostPropertyValue[] values) =>
        AddAsync(toolboxItemId, parentIndex, box, index, place, values, replaceContent: false);

    /// <summary>
    /// Adds a toolbox item as <see cref="AddAsync(string, int, ValueTuple{double, double, double, double}, int?, bool, HostPropertyValue[])"/>
    /// does. A parent whose content is text (a <c>&lt;Button&gt;OK&lt;/Button&gt;</c>; Phase 16r) loses it, so without
    /// <paramref name="replaceContent"/> the drop is refused with <see cref="ConfirmationRequiredException"/>, for the
    /// client to ask first as Visual Studio does. An inline host (TextBlock) keeps its text as a Run.
    /// </summary>
    public Task<EditResult?> AddAsync(string toolboxItemId, int parentIndex, (double X, double Y, double W, double H) box, int? index, bool place, HostPropertyValue[] values, bool replaceContent)
    {
        // A data member dragged from the data panel (Phase 9d): data:<component it was listed for>:<path>.
        if (toolboxItemId.StartsWith(DataPrefix, StringComparison.Ordinal))
        {
            string[] parts = toolboxItemId[DataPrefix.Length..].Split(':', 2);
            HostElementLayout dataParent = Layout[parentIndex] ?? throw new EditException("The parent is not on the surface.");
            if (!dataParent.AcceptsChildren)
            {
                throw new EditException($"{dataParent.TypeName} cannot take another child.");
            }

            return RunAsync(new HostEdit
            {
                Kind = HostEditKind.AddBound,
                Target = parentIndex,
                Indexes = parts.Length == 2 && ComponentIds.Parse(parts[0]) is int listedFor and >= 0 ? [listedFor] : [],
                Name = parts.Length == 2 ? parts[1] : parts[0],
                Items = [new HostPlacement(-1, box.X, box.Y, box.W, box.H)],
            });
        }

        Toolbox.Item item = Toolbox.Find(toolboxItemId) ?? throw new EditException($"Unknown toolbox item '{toolboxItemId}'.");
        HostElementLayout parent = Layout[parentIndex] ?? throw new EditException("The parent is not on the surface.");
        if (item.IsInline ? !parent.AcceptsInlines : !parent.AcceptsChildren)
        {
            throw new EditException(item.IsInline ? $"A {item.TypeName} goes into text: a TextBlock, not a {parent.TypeName}." : $"{parent.TypeName} cannot take another child.");
        }

        if (!item.IsInline && !replaceContent && XamlEditor.HasTextContent(Model, Model.Elements[parentIndex]))
        {
            throw new ConfirmationRequiredException($"The content of this {parent.TypeName} is text. Replace it with the new {item.DisplayName}?");
        }

        // The WPF namespace may have a prefix (Phase 16r: <wpf:Button>); it must be declared on the root.
        if (item.TypeNamespace is null && !Model.Root.Attributes.Any(a => a.Value == WpfNamespace && (a.Name == "xmlns" || a.Name.StartsWith("xmlns:", StringComparison.Ordinal))))
        {
            throw new EditException("Adding controls needs the WPF namespace declared on the document's root element.");
        }

        return RunAsync(new HostEdit
        {
            Kind = HostEditKind.Add,
            Target = parentIndex,
            Items = [new HostPlacement(-1, box.X, box.Y, box.W, box.H)],
            TypeNamespace = item.TypeNamespace ?? WpfNamespace,
            TypeName = item.TypeName,
            DefaultWidth = item.Width,
            DefaultHeight = item.Height,
            Position = index,
            NoPlacement = !place || item.IsInline,
            ReplaceContent = replaceContent,
            Sizing = item.Sizing,
            Values = values,
        });
    }

    /// <summary>Sets (or with nulls removes) the document's design size (Phase 9e).</summary>
    public Task<EditResult?> SetDesignSizeAsync(double? width, double? height) =>
        RunAsync(new HostEdit
        {
            Kind = HostEditKind.SetDesignSize,
            Target = 0,
            Text = width is double w && height is double h ? FormattableString.Invariant($"{w},{h}") : null,
        });

    /// <summary>Replaces the user's snap lines (one undo step); the selection stays.</summary>
    public Task<EditResult?> SetSnapLinesAsync(IEnumerable<(bool Vertical, double Position)> lines) =>
        RunAsync(new HostEdit { Kind = HostEditKind.SetSnapLines, Indexes = [.. selection], Text = DocumentSnapLines.Format(lines) });

    /// <summary>Moves one of the user's snap lines and the elements on it (one undo step).</summary>
    public Task<EditResult?> MoveSnapLineAsync(bool vertical, double from, double to)
    {
        IReadOnlyList<(bool Vertical, double Position)> lines = DocumentSnapLines.Get(Model);
        int at = lines.ToList().FindIndex(l => l.Vertical == vertical && Math.Abs(l.Position - from) < 0.5);
        if (at < 0)
        {
            throw new EditException("There is no such snap line.");
        }

        to = Math.Round(to);
        return RunAsync(new HostEdit
        {
            Kind = HostEditKind.SetSnapLines,
            Indexes = [.. selection],
            Text = DocumentSnapLines.Format(lines.Select((l, i) => i == at ? (vertical, to) : l)),
            Items = SnapLineMove.Plan(Layout, vertical, lines[at].Position, to, [.. lines.Where((l, i) => i != at && l.Vertical == vertical).Select(l => l.Position)], IsLocked),
        });
    }

    /// <summary>The prefix of the ids of data members dropped like toolbox items: <c>data:componentId:path</c>.</summary>
    public const string DataPrefix = "data:";

    /// <summary>Sets (or with a null type removes) an element's design-time data context (Phase 9d).</summary>
    /// <param name="index">The element.</param>
    /// <param name="typeId">The type, <c>Assembly:Namespace.Type</c>, or null.</param>
    public Task<EditResult?> SetDataContextAsync(int index, string? typeId)
    {
        string? ns = null;
        string? name = null;
        if (typeId is not null)
        {
            string[] parts = typeId.Split(':', 2);
            int dot = parts.Length == 2 ? parts[1].LastIndexOf('.') : -1;
            if (dot <= 0)
            {
                throw new EditException($"'{typeId}' is not a type of the project.");
            }

            ns = $"clr-namespace:{parts[1][..dot]};assembly={parts[0]}";
            name = parts[1][(dot + 1)..];
        }

        return RunAsync(new HostEdit { Kind = HostEditKind.SetDataContext, Target = index, TypeNamespace = ns, TypeName = name });
    }

    public EditResult? Delete(IReadOnlyList<int> indexes)
    {
        int[] targets = TopLevel(indexes.Where(i => Layout[i]?.ParentIndex >= 0 || (Layout[i] is null && i > 0)));
        if (targets.Length == 0)
        {
            return null;
        }

        RefuseLocked(targets, "deleted");
        RefuseInherited(targets, "deleted");
        (int, int)? removed = targets.Length == 1 ? (Model.Elements[targets[0]].Span.Start, Model.Elements[targets[0]].Span.Length) : null;
        var tx = new Transaction(this);
        foreach (int index in targets.OrderByDescending(i => i))
        {
            tx.Apply(XamlEditor.RemoveElement(tx.Model, tx.Model.Elements[index]));
        }

        return tx.Commit([]) is { } result ? result with { Removed = removed } : null;
    }

    public void Copy(IReadOnlyList<int> indexes)
    {
        int[] targets = TopLevel(indexes.Where(i => i > 0 && i < Model.Elements.Count));
        if (targets.Length == 0)
        {
            return;
        }

        RefuseInherited(targets, "copied");
        Clipboard = ClipboardItems(targets);
    }

    // The markup of elements as Copy takes it (indented as at the top level) and where they are.
    private List<ClipboardItem> ClipboardItems(IEnumerable<int> targets) =>
        [.. targets.Select(i =>
        {
            XamlElement element = Model.Elements[i];
            string indent = IndentOf(element.Span.Start);
            string text = Model.Text.Substring(element.Span.Start, element.Span.Length).Replace("\r\n", "\n", StringComparison.Ordinal);
            string[] lines = text.Split('\n');
            for (int l = 1; l < lines.Length; l++)
            {
                lines[l] = lines[l].StartsWith(indent, StringComparison.Ordinal) ? lines[l][indent.Length..] : lines[l];
            }

            HostElementLayout? layout = Layout[i];
            return new ClipboardItem(string.Join('\n', lines), layout is null ? null : (layout.X, layout.Y, layout.Width, layout.Height));
        })];

    public EditResult? Cut(IReadOnlyList<int> indexes)
    {
        RefuseLocked(indexes, "cut");
        RefuseInherited(indexes, "cut");
        Copy(indexes);
        return Delete(indexes);
    }

    public Task<EditResult?> PasteAsync(int? targetIndex)
    {
        if (Clipboard is not { Count: > 0 } items)
        {
            return Task.FromResult<EditResult?>(null);
        }

        // Into the selected container, else into the selection's container, else into the root.
        int container = targetIndex
            ?? (selection.Count > 0 && Layout[selection[0]] is { } s ? (s.AcceptsChildren ? s.Index : Math.Max(0, s.ParentIndex)) : Layout.Root?.Index ?? 0);
        HostElementLayout parent = Layout[container] ?? throw new EditException("The paste target is not on the surface.");
        if (!parent.AcceptsChildren)
        {
            throw new EditException($"{parent.TypeName} cannot take another child.");
        }

        return RunAsync(new HostEdit
        {
            Kind = HostEditKind.Paste,
            Target = container,
            Paste = [.. items.Select(i => new HostPasteItem(i.Markup, i.Bounds is { } b ? [b.X, b.Y, b.W, b.H] : null))],
        });
    }

    /// <summary>Sets (or resets, with null) a property of elements (one undo step).</summary>
    public Task<EditResult?> SetPropertyAsync(int[] indexes, string name, string? text) =>
        RunAsync(new HostEdit { Kind = HostEditKind.SetProperty, Indexes = indexes, Name = name, Text = text });

    /// <summary>Sets a property to object markup, written as a property element (a gradient brush; one undo step).</summary>
    public Task<EditResult?> SetPropertyMarkupAsync(int[] indexes, string name, string markup) =>
        RunAsync(new HostEdit { Kind = HostEditKind.SetProperty, Indexes = indexes, Name = name, Text = markup, IsMarkup = true });

    /// <summary>
    /// A property grid command (Phase 16n; one undo step): <c>local</c> (Convert to Local Value), <c>new</c> (a new object
    /// of <paramref name="typeId"/>) or <c>transform</c> (the Transform editor's <paramref name="values"/>).
    /// </summary>
    public Task<EditResult?> PropertyCommandAsync(int[] indexes, string name, string command, string? typeId = null, HostPropertyValue[]? values = null) =>
        RunAsync(new HostEdit { Kind = HostEditKind.PropertyCommand, Indexes = indexes, Name = name, Text = command, TypeName = typeId, Values = values ?? [] });

    /// <summary>Sets (or with null, removes) the design-time value <c>d:Name</c> of elements (Phase 16p; one undo step).</summary>
    public Task<EditResult?> SetDesignTimeValueAsync(int[] indexes, string name, string? text) =>
        RunAsync(new HostEdit { Kind = HostEditKind.DesignTimeValue, Indexes = indexes, Name = name, Text = text });

    /// <summary>Wires (or with null, unwires) an event handler attribute (one undo step).</summary>
    public Task<EditResult?> SetEventAsync(int index, string name, string? handler) =>
        RunAsync(new HostEdit { Kind = HostEditKind.SetEvent, Target = index, Name = name, Text = handler });

    /// <summary>Gets the root's <c>x:Class</c>, or null.</summary>
    public string? XClass => Model.Root.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Class", StringComparison.Ordinal)
        && Model.Root.Attribute("xmlns:" + a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)])?.Value == "http://schemas.microsoft.com/winfx/2006/xaml")?.Value;

    /// <summary>Commits text the surface host produced (an editor surface changed the document) as one undo step.</summary>
    public EditResult? CommitText(string text)
    {
        if (text == Model.Text)
        {
            return null;
        }

        string before = Model.Text;
        PushUndo(before);
        XamlDocument previous = Model;
        Model = Model.Apply([new SourceEdit(0, before.Length, text)]);
        selection = KeepInherited(previous, selection);
        return new EditResult(before, Model.Text, selection);
    }

    /// <summary>
    /// Commits a text edit the server made itself (the Resources panel's rename, delete and add; Phase 16s) as one undo
    /// step. The selection follows its elements: those starting before or after the changed text stay selected, those
    /// starting in it are dropped.
    /// </summary>
    /// <param name="after">The document's text after the change.</param>
    /// <param name="allowEmpty">
    /// Whether a step with no text change is made (Phase 16s: the step's change is another file's only, linked to it).
    /// </param>
    public EditResult? CommitSource(XamlDocument after, bool allowEmpty = false)
    {
        if (after.Text == Model.Text && !allowEmpty)
        {
            return null;
        }

        string before = Model.Text;
        SourceEdit change = Diff(before, after.Text);
        int delta = change.NewText.Length - change.Length;
        var kept = new List<int>();
        foreach (int index in selection.Where(i => i < Model.WrittenElements.Count))
        {
            TextSpan span = Model.Elements[index].Span;
            int? start = span.Start < change.Start ? span.Start : span.Start >= change.End ? span.Start + delta : null;
            if (start is int s && after.Elements.FirstOrDefault(e => e.Span.Start == s) is { } found)
            {
                kept.Add(found.Index);
            }
        }

        PushUndo(before);
        XamlDocument previous = Model;
        Model = after.WithInherited(previous.Inherited);
        selection = [.. kept, .. KeepInherited(previous, selection.Where(i => i >= previous.WrittenElements.Count))];
        return new EditResult(before, Model.Text, selection);
    }

    /// <summary>
    /// Takes a text as the source: the IDE buffer's (Phase 10), or the split view's XAML pane (Phase 15c). In IDE hosts
    /// the IDE owns undo, so the designer's own history is cleared. With <paramref name="keepHistory"/> (standalone) the
    /// change is an undo step of the designer's history, as typing is in Visual Studio's split view; typing in quick
    /// succession is one step. The selection keeps the elements that still exist. Throws
    /// <see cref="XamlSyntaxException"/> when the text does not parse; the model is then unchanged.
    /// </summary>
    public EditResult? ReplaceText(string text, bool keepHistory = false)
    {
        if (text == Model.Text)
        {
            return null;
        }

        string before = Model.Text;
        XamlDocument previous = Model;
        Model = Model.Apply([new SourceEdit(0, before.Length, text)]);
        if (!keepHistory)
        {
            undo.Clear();
            redo.Clear();
        }
        else if (!(typingSince is { } since && DateTime.UtcNow - since < TypingStep && undo.Count > 0))
        {
            PushUndo(before);
        }
        else
        {
            redo.Clear();
        }

        typingSince = keepHistory ? DateTime.UtcNow : null;
        selection = KeepInherited(previous, selection);
        return new EditResult(before, Model.Text, selection);
    }

    // Typing in the split view merges into one undo step while the pauses stay below this.
    private static readonly TimeSpan TypingStep = TimeSpan.FromSeconds(1.5);
    private DateTime? typingSince;

    /// <summary>Moves elements to another parent or position in the tree (one undo step).</summary>
    public Task<EditResult?> ReparentAsync(int[] indexes, int parent, int position, HostPropertyValue[]? values = null)
    {
        RefuseLocked(indexes, "moved");
        return RunAsync(new HostEdit { Kind = HostEditKind.Reparent, Indexes = indexes, Target = parent, Position = position, Values = values ?? [] });
    }

    /// <summary>
    /// Hides or shows, and locks or unlocks, elements at design time (Phase 16m; one undo step): <c>d:IsHidden</c> and
    /// <c>d:IsLocked</c>, with the namespaces declared when missing. The root cannot be hidden.
    /// </summary>
    public Task<EditResult?> SetDesignFlagsAsync(int[] indexes, bool? hidden, bool? locked)
    {
        if (hidden == true && indexes.Contains(Model.Root.Index))
        {
            throw new EditException("The root element cannot be hidden.");
        }

        // A template's parts are built by the template, not by the loader, so d:IsHidden would do nothing on them.
        if (hidden == true && indexes.Any(i => Layout[i]?.TemplateOf is not null))
        {
            throw new EditException("The parts of a template cannot be hidden.");
        }

        HostPropertyValue[] values = [
            .. hidden is { } h ? [new HostPropertyValue("IsHidden", h ? "True" : null)] : Array.Empty<HostPropertyValue>(),
            .. locked is { } l ? [new HostPropertyValue("IsLocked", l ? "True" : null)] : Array.Empty<HostPropertyValue>()];
        return RunAsync(new HostEdit { Kind = HostEditKind.DesignFlag, Indexes = indexes, Values = values });
    }

    /// <summary>Sets several properties of elements (one undo step; Phase 14).</summary>
    public Task<EditResult?> SetPropertiesAsync(int[] indexes, HostPropertyValue[] values) =>
        RunAsync(new HostEdit { Kind = HostEditKind.SetProperties, Indexes = indexes, Values = values });

    /// <summary>Toggles an alignment pin (one undo step).</summary>
    public Task<EditResult?> PinAsync(int index, string side)
    {
        RefuseLocked([index], "realigned");
        return RunAsync(new HostEdit { Kind = HostEditKind.Pin, Target = index, Name = side });
    }

    /// <summary>Gets the key of the resource the last edit created (Phase 15b).</summary>
    public string? LastResourceKey { get; private set; }

    /// <summary>Gets the markup of the resource the last edit made for another file (Phase 15e).</summary>
    public string? LastResourceMarkup { get; private set; }

    /// <summary>
    /// Creates a style, template or value resource for an element (one undo step; Phase 15b). With
    /// <paramref name="externalKeys"/> (the keys of another file), only the reference is written here and the resource's
    /// markup is left in <see cref="LastResourceMarkup"/> for that file (Phase 15e).
    /// </summary>
    public Task<EditResult?> CreateResourceAsync(int index, string kind, string? key, string? property, bool applyToAll, string[]? externalKeys = null, string? sourceMarkup = null, int? owner = null) =>
        RunAsync(new HostEdit { Kind = HostEditKind.Resource, Target = index, Resource = new HostResourceEdit(kind, key, property, applyToAll, externalKeys, sourceMarkup, owner) });

    /// <summary>
    /// Applies a resource to an element as a drop from the Resources panel does (one undo step; Phase 16s); the property
    /// set is in <see cref="LastResourceKey"/>.
    /// </summary>
    public Task<EditResult?> ApplyResourceAsync(int index, string key) =>
        RunAsync(new HostEdit { Kind = HostEditKind.ApplyResource, Target = index, Name = key });

    /// <summary>Runs a context menu layout command on elements, the primary first (one undo step; Phase 15a).</summary>
    public Task<EditResult?> ArrangeAsync(int[] indexes, string command, string? containerType)
    {
        RefuseLocked(indexes, "rearranged");
        return RunAsync(new HostEdit { Kind = HostEditKind.Arrange, Indexes = indexes, Name = command, TypeName = containerType });
    }

    /// <summary>Edits a Grid's rows or columns (one undo step).</summary>
    public Task<EditResult?> GridTrackAsync(int index, HostTrack track)
    {
        // A locked Grid keeps its rows and columns; a track edit renumbers the children, so a locked child refuses too.
        RefuseLocked([index], "changed");
        if (index >= 0 && index < Model.Elements.Count)
        {
            RefuseLocked(Model.Elements[index].Elements.Where(e => !e.IsPropertyElement).Select(e => e.Index), "moved to another track");
        }

        return RunAsync(new HostEdit { Kind = HostEditKind.GridTrack, Target = index, Track = track });
    }

    /// <summary>Invokes a smart-tag command of an element (one undo step).</summary>
    public Task<EditResult?> InvokeAsync(int index, string actionId)
    {
        RefuseLocked([index], "changed by a smart-tag command");
        return RunAsync(new HostEdit { Kind = HostEditKind.Invoke, Target = index, ActionId = actionId });
    }

    /// <summary>Runs an extension's context menu entry on elements (Phase 16r): one undo step.</summary>
    public Task<EditResult?> RunMenuItemAsync(int[] indexes, string itemId)
    {
        RefuseLocked(indexes, "changed by a context menu command");
        return RunAsync(new HostEdit { Kind = HostEditKind.MenuCommand, Indexes = indexes, ActionId = itemId });
    }

    public async Task<EditResult?> NudgeAsync(double dx, double dy)
    {
        HostPlacement[] moves = [.. selection
            .Select(i => Layout[i])
            .Where(e => e is not null && e.ParentIndex >= 0 && Layout[e.ParentIndex]!.FreeForm && !IsLocked(e.Index))
            .Select(e => new HostPlacement(e!.Index, e.X + dx, e.Y + dy, e.Width, e.Height))];
        if (moves.Length > 0)
        {
            return await RunAsync(new HostEdit { Kind = HostEditKind.Move, Items = moves });
        }

        // In a flow panel (StackPanel, WrapPanel, DockPanel) the arrows change the Margin, as in Visual Studio.
        int[] flow = [.. selection.Where(i => Layout[i] is { ParentIndex: >= 0 } e && Layout[e.ParentIndex] is { FreeForm: false } && !IsLocked(i))];
        return flow.Length == 0 ? null : await RunAsync(new HostEdit
        {
            Kind = HostEditKind.Arrange,
            Indexes = flow,
            Name = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"margin:{dx},{dy}"),
        });
    }

    /// <summary>Gets the number of undo steps (an MCP apply merges the steps it made above it into one).</summary>
    public int UndoDepth => undo.Count;

    /// <summary>
    /// Merges the undo steps above <paramref name="depth"/> into one: the text before the first of them, and one change
    /// of a linked file (an event handler's code-behind). Returns false, changing nothing, when they change more than
    /// one other file, which one step cannot hold.
    /// </summary>
    public bool MergeUndo(int depth)
    {
        if (undo.Count - depth < 2)
        {
            return true;
        }

        UndoStep[] steps = [.. undo.Take(undo.Count - depth)];
        FileChange[] linked = [.. steps.Select(s => s.Linked).OfType<FileChange>()];
        if (linked.Select(l => l.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
        {
            return false;
        }

        foreach (UndoStep _ in steps)
        {
            undo.Pop();
        }

        UndoStep first = steps[^1];
        FileChange? change = linked.Length == 0 ? null : new FileChange(linked[^1].Path, linked[^1].Before, linked[0].After, linked.Any(l => l.AffectsRendering));
        undo.Push(new UndoStep(first.Text, change, first.Selection));
        return true;
    }

    /// <summary>Forgets the steps undone (an apply that failed and was undone leaves nothing to redo).</summary>
    public void ClearRedo() => redo.Clear();

    public EditResult? Undo()
    {
        if (undo.Count == 0)
        {
            return null;
        }

        string before = Model.Text;
        typingSince = null;
        UndoStep step = undo.Pop();
        redo.Push(new UndoStep(before, step.Linked));
        XamlDocument previous = Model;
        Model = Model.Apply([new SourceEdit(0, before.Length, step.Text)]);
        selection = Followed(previous);
        if (selection.Count == 0 && step.Selection is { Length: > 0 } restored)
        {
            selection = [.. restored.Where(i => i < Model.Elements.Count)];
        }

        return new EditResult(before, Model.Text, selection, step.Linked?.Inverse);
    }

    public EditResult? Redo()
    {
        if (redo.Count == 0)
        {
            return null;
        }

        string before = Model.Text;
        typingSince = null;
        UndoStep step = redo.Pop();
        undo.Push(new UndoStep(before, step.Linked));
        XamlDocument previous = Model;
        Model = Model.Apply([new SourceEdit(0, before.Length, step.Text)]);
        selection = Followed(previous);
        return new EditResult(before, Model.Text, selection, step.Linked);
    }

    // The selected elements still there after an undo or redo stay selected, followed from the text before as
    // the design-time view state is (16c): an element the step removes, or one it cannot be told apart from
    // a replacement, is dropped. An open menu (16q) then stays open on its still-selected owner or item.
    private List<int> Followed(XamlDocument previous)
    {
        Func<XamlElement, XamlElement?> follow = SurfaceHost.ViewState.Follow(previous, Model);
        return [.. selection
            .Where(i => i < previous.Elements.Count)
            .Select(i => InheritedIndex(previous.InheritedBy(previous.Elements[i])?.Name) ?? (previous.Elements[i].IsUnwritten ? null : follow(previous.Elements[i])?.Index))
            .OfType<int>()
            .Distinct()];
    }

    /// <summary>
    /// Links a change of another file to the last undo step (Phase 16g): undoing the step reverts the file too, redoing
    /// it makes the change again, as one step (Visual Studio's global undo across files). Returns false, linking nothing,
    /// when the last step is not the one that went from <paramref name="stepBefore"/>.
    /// </summary>
    public bool LinkLastStep(FileChange change, string stepBefore)
    {
        // Only the step this edit pushed: one whose text to go back to is the edit's text before. (A burst of typing
        // in the split view merges into an earlier step and pushes none.)
        if (undo.Count == 0 || undo.Peek().Text != stepBefore || undo.Peek().Linked is not null)
        {
            return false;
        }

        undo.Push(undo.Pop() with { Linked = change });
        return true;
    }

    /// <summary>
    /// Takes back the step that produced <paramref name="result"/> (Phase 16g: its other file could not be changed):
    /// the text before it, its undo entry and the selection before it. The redo history the step cleared is not restored.
    /// </summary>
    public void RevertStep(EditResult result, IReadOnlyList<int> selectionBefore)
    {
        if (Model.Text != result.NewText)
        {
            return;
        }

        if (undo.Count > 0 && undo.Peek().Text == result.OldText)
        {
            undo.Pop();
        }

        Model = Model.Apply([new SourceEdit(0, Model.Text.Length, result.OldText)]);
        selection = [.. selectionBefore];
    }

    /// <summary>
    /// Makes the step that produced <paramref name="result"/> end in <paramref name="text"/> instead (Phase 16h:
    /// its edit was re-applied on the IDE's <paramref name="buffer"/>, which had moved on). The undo entry is the step's,
    /// going back to that buffer. When the text does
    /// not parse, the model keeps the step's text and <paramref name="document"/> remembers the text as the IDE's
    /// unparsed one (as an update that does not parse). Returns the step's result with its new text.
    /// </summary>
    public EditResult RebaseStep(EditResult result, string text, string buffer, Documents.SurfaceDocument? document)
    {
        // Undo of the step goes back to the buffer it was re-applied on: the typing stays (Phase 16h). A step merged into
        // an earlier entry (typing in quick succession) goes back to that entry's text with the typing applied on it, or,
        // when the typing overlaps what the entry takes back, to the buffer.
        if (undo.Count > 0)
        {
            UndoStep top = undo.Pop();
            string back = top.Text == result.OldText ? buffer : TextRebase.Rebase(result.OldText, buffer, top.Text) ?? buffer;
            undo.Push(top with { Text = back });
        }

        XamlDocument previous = Model;
        try
        {
            Model = Model.Apply([new SourceEdit(0, Model.Text.Length, text)]);
        }
        catch (XamlSyntaxException e) when (document is not null)
        {
            document.TextError = new Protocol.Messages.Diagnostic { Severity = Protocol.Messages.DiagnosticSeverity.Error, Message = e.Message, Path = Path, Line = e.Line, Column = e.Column, Code = "xaml-syntax" };
            document.UnparsedText = text;
            return result;
        }

        selection = KeepInherited(previous, selection);
        return result with { NewText = Model.Text, Selection = selection };
    }

    /// <summary>The bytes to write on save (same encoding and BOM as the file); marks the document clean.</summary>
    public byte[] Save() => Save(null);

    /// <summary>
    /// The bytes to write on save; <paramref name="unparsed"/>, when given, is written instead of the model's text (the
    /// text typed while the XAML has errors), in the file's encoding. Marks the document clean: the text written
    /// is the saved text, so a later change of the unparsed text, or going back to the model's, is a change again.
    /// </summary>
    public byte[] Save(string? unparsed)
    {
        SavedText = unparsed ?? Model.Text;
        if (unparsed is null || unparsed == Model.Text)
        {
            return Model.Save();
        }

        byte[] preamble = Model.HasByteOrderMark ? Model.Encoding.GetPreamble() : [];
        return [.. preamble, .. Model.Encoding.GetBytes(unparsed)];
    }

    /// <summary>The single smallest edit turning <paramref name="before"/> into <paramref name="after"/>.</summary>
    public static SourceEdit Diff(string before, string after)
    {
        int prefix = 0;
        int max = Math.Min(before.Length, after.Length);
        while (prefix < max && before[prefix] == after[prefix])
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < max - prefix && before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix])
        {
            suffix++;
        }

        return new SourceEdit(prefix, before.Length - prefix - suffix, after.Substring(prefix, after.Length - prefix - suffix));
    }

    // ---------------------------------------------------------------- internals

    // A property grid sub-row (Phase 16n): an object written inside a property element of a selected element (the
    // Effect of a selected Button), not a child element of it.
    private bool IsSubRowOf(int index, int selected)
    {
        XamlElement inner = Model.Elements[index];
        XamlElement outer = Model.Elements[selected];
        if (!(inner.Span.Start > outer.Span.Start && inner.Span.End <= outer.Span.End))
        {
            return false;
        }

        // The nearest enclosing element is a property element.
        XamlElement? parent = Model.Elements.Where(e => e.Index != index && e.Span.Start <= inner.Span.Start && e.Span.End >= inner.Span.End)
            .MaxBy(e => e.Span.Start);
        return parent is { IsPropertyElement: true };
    }

    /// <summary>Runs an edit in the surface host (the extensibility API) and commits its text as one undo step.</summary>

    private async Task<EditResult?> RunAsync(HostEdit edit)
    {
        HostResponse response = await (Host ?? throw new InvalidOperationException("The document has no surface host.")).Invoke(edit);
        LastFailures = response.Failures ?? [];
        LastViewChanged = response.ViewChanged;
        LastResourceKey = response.ResourceKey;
        LastResourceMarkup = response.ResourceMarkup;
        if (response.Error is not null)
        {
            throw new EditException(response.Error);
        }

        if (response.Text is null || response.Text == Model.Text)
        {
            return null;
        }

        // A property of an object written inside a property element of a selected element (the grid's sub-rows, Phase
        // 16n) leaves the selection as it was: such an edit changes nothing before or around the selected elements, so
        // their indexes stay. Any other edit (a child's TabIndex from the tab order, a smart tag) selects as before.
        bool nested = edit.Kind is HostEditKind.SetProperty or HostEditKind.PropertyCommand && selection.Count > 0
            && !edit.Indexes.Order().SequenceEqual(selection.Order())
            && edit.Indexes.All(i => i >= 0 && i < Model.Elements.Count && selection.Any(s => s != i && s < Model.Elements.Count && IsSubRowOf(i, s)));
        string before = Model.Text;
        PushUndo(before);
        Model = Model.Apply([new SourceEdit(0, before.Length, response.Text)]);
        selection = nested ? selection : [.. response.Selection ?? []];
        return new EditResult(before, Model.Text, selection);
    }

    private void PushUndo(string before)
    {
        typingSince = null;
        undo.Push(new UndoStep(before, Selection: [.. selection]));
        if (undo.Count > MaxUndo)
        {
            UndoStep[] kept = [.. undo.Take(MaxUndo)];
            undo.Clear();
            foreach (UndoStep step in kept.Reverse())
            {
                undo.Push(step);
            }
        }

        redo.Clear();
    }

    private int[] TopLevel(IEnumerable<int> indexes)
    {
        int[] all = [.. indexes.Distinct()];
        return [.. all.Where(i => !all.Any(o => o != i && IsInside(i, o)))];
    }

    private bool IsInside(int index, int ancestor)
    {
        for (XamlElement? e = Model.Elements[index].Parent; e is not null; e = e.Parent)
        {
            if (e.Index == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    private string IndentOf(int offset)
    {
        int lineStart = Model.Text.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1;
        int end = lineStart;
        while (end < offset && Model.Text[end] is ' ' or '\t')
        {
            end++;
        }

        return Model.Text[lineStart..end];
    }

    private sealed record DragSession(DragKind Kind, string? Handle, int[] Components);

    // One undo or redo entry: the document's text to go back to, and the other file's change made with the step.
    // Selection: the elements selected before the step (indexes in Text), selected again by its undo when none of the
    // selected ones is left (deleted elements come back selected).
    private sealed record UndoStep(string Text, FileChange? Linked = null, int[]? Selection = null);

    /// <summary>A sequence of edits forming one undo step.</summary>
    private sealed class Transaction(DocumentEditor editor)
    {
        private readonly string before = editor.Model.Text;

        public XamlDocument Model { get; private set; } = editor.Model;

        public XamlElement Element(int index) =>
            index >= 0 && index < Model.Elements.Count ? Model.Elements[index] : throw new EditException($"{ComponentIds.Of(index)} does not exist.");

        public XamlElement Marked(string tag) =>
            Model.Elements.FirstOrDefault(e => e.Attribute(Marker)?.Value == tag) ?? throw new InvalidOperationException($"Marker {tag} was lost.");

        public void Apply(IReadOnlyList<SourceEdit> edits)
        {
            if (edits.Count > 0)
            {
                Model = Model.Apply(edits);
            }
        }

        /// <summary>Removes the markers, records the undo step and returns the result (selecting the marked elements).</summary>
        public EditResult? Commit(IReadOnlyList<int>? select = null)
        {
            int[] marked = [.. Model.Elements.Where(e => e.Attribute(Marker) is not null).Select(e => e.Index)];
            foreach (int index in marked.OrderByDescending(i => i))
            {
                Model = Model.Apply(XamlEditor.RemoveAttribute(Model, Model.Elements[index], Marker));
            }

            if (Model.Text == before)
            {
                return null;
            }

            editor.PushUndo(before);
            editor.Model = Model;
            editor.selection = [.. select ?? marked];
            return new EditResult(before, Model.Text, editor.selection);
        }
    }
}

/// <summary>A copied element: its markup without the outer indentation, and where it was.</summary>
/// <param name="Markup">The markup.</param>
/// <param name="Bounds">Its box when copied, if it was on the surface.</param>
internal sealed record ClipboardItem(string Markup, (double X, double Y, double W, double H)? Bounds);
