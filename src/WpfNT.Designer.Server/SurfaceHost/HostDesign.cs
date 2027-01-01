// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Metadata;
using WpfNT.Designer.Extensibility.PropertyEditing;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// The design session of one XAML document in the surface host: the model over the same text the server has,
/// the live views from the load, and the commands that run extension code. Use on the UI thread.
/// </summary>
internal sealed partial class HostDesign
{
    private readonly Dictionary<int, FrameworkElement> live = [];
    private readonly FrameworkElement root;
    private readonly XamlDocument document;
    private readonly string? path;
    private readonly LoadResult load;

    // The document as it is saved: without the elements added for the inherited ones that it does not mention.
    private readonly XamlDocument saved;

    public HostDesign(XamlDocument document, LoadResult load, FrameworkElement root, FeatureHost features, string? path = null, XamlDocument? saved = null)
    {
        this.saved = saved ?? document;
        this.path = path;
        this.load = load;
        this.root = root;
        this.document = document;
        AddLive();
        Features = features;
        Context = new EditingContext();
        // Subscribers to context items are extension code (Phase 16r): a failure is reported, the others still run, and
        // a subscriber whose type is disabled (FeatureHost.FailureLimit failures) is not called again.
        Context.Items.CallbackFailed = (type, e) =>
        {
            features.ReportFailure(type, e);
            return !features.IsDisabled(type);
        };
        Context.Services.CallbackFailed = (type, e) =>
        {
            features.ReportFailure(type, e);
            return !features.IsDisabled(type);
        };
        Model = new XamlModelService(document, Context, item => item.LoadIndex >= 0 && live.TryGetValue(item.LoadIndex, out FrameworkElement? fe) ? new LiveView(fe, this) : null,
            localAssembly: XamlLoader.LocalAssemblyFor(path));
        Model.InheritedParents = InheritedParent;
        Model.CallbackFailed = (type, e) =>
        {
            features.ReportFailure(type, e);
            return !features.IsDisabled(type);
        };
        menus = new MenuView(document, load.Nodes, root);
        Commands = new DesignCommands(Model, features);
    }

    private readonly List<AdornerProvider> active = [];

    // Menus shown open on the surface (Phase 16q; view state).
    private readonly MenuView menus;

    /// <summary>Gets the menus shown open (Phase 16q): visuals the renderer draws above the document, at their origins.</summary>
    public IReadOnlyList<(FrameworkElement Visual, Point Origin)> MenuLayers => menus.Layers;

    /// <summary>Gets the document's elements shown in open menus (Phase 16q).</summary>
    public IReadOnlyDictionary<int, FrameworkElement> MenuParts => menus.Parts;

    /// <summary>Gets the path of the element the open menus are shown for, kept across reloads (Phase 16q), or null.</summary>
    public int[]? MenuPath => menus.ShownPath;

    /// <summary>
    /// What a reloaded document takes over from the design before it: its template scope (on the same control and
    /// template property; Phase 15g, 16q) or else its open menus (Phase 16q). After an in-place reload both
    /// designs share the live tree, so the old one first leaves its scope: what it changed there (an item template's
    /// sample item) is undone, not inherited. Use on the UI thread.
    /// </summary>
    /// <param name="previous">The design before the reload, or null.</param>
    /// <param name="next">The design of the reloaded document, or null.</param>
    /// <param name="inPlace">Whether the reload kept the live tree.</param>
    public static void CarryOver(HostDesign? previous, HostDesign? next, bool inPlace)
    {
        (int[]? scopePath, string? scopeProperty, int[]? menuPath) = (previous?.TemplateScopePath, previous?.TemplateProperty, previous?.MenuPath);
        if (inPlace)
        {
            previous?.LeaveTemplate();
        }

        if (scopePath is not null)
        {
            next?.EnterTemplate(scopePath, scopeProperty);
        }
        else if (menuPath is not null)
        {
            next?.ShowMenusAt(menuPath);
        }

        // The context items (Phase 16r): the tool and the view go on; the server sends the selection again.
        if (previous is not null && next is not null)
        {
            next.shownViewport = previous.shownViewport;
            next.SetTool(previous.Context.Items.GetValue<Tool>().CreationToolboxItemId);
            next.PublishView();
        }
    }

    // A drop the user confirmed may replace the parent's text content (Phase 16r); nothing else may.
    private CommandResult ReplacingText(bool allowed, Func<CommandResult> add)
    {
        Model.ReplaceTextContent = allowed;
        try
        {
            return add();
        }
        finally
        {
            Model.ReplaceTextContent = false;
        }
    }

    // ------------------------------------------------------------ context items (Phase 16r)

    private RenderViewport? shownViewport;

    /// <summary>Publishes the server's selection (primary first) as the <see cref="Selection"/> context item, when it changed.</summary>
    public bool SetSelection(IEnumerable<int> indexes) => Model.SetSelection(indexes);

    /// <summary>Publishes the active tool (a toolbox item id, or null for the pointer) as the <see cref="Tool"/> context item.</summary>
    public bool SetTool(string? toolboxItemId) => Model.SetTool(toolboxItemId);

    /// <summary>Takes the viewport the surface is shown in and publishes the <see cref="DesignView"/> context item when it changed.</summary>
    public void ShowViewport(RenderViewport viewport)
    {
        shownViewport = viewport;
        // Frames report no failures: what a view subscriber did wrong is kept for the next request that reports them.
        Features.Failed += deferred.Add;
        try
        {
            PublishView();
        }
        finally
        {
            Features.Failed -= deferred.Add;
        }
    }

    private readonly List<FeatureFailure> deferred = [];

    /// <summary>Takes the failures of extension code that happened while frames were rendered (Phase 16r).</summary>
    public FeatureFailure[] TakeDeferredFailures()
    {
        FeatureFailure[] taken = [.. deferred];
        deferred.Clear();
        return taken;
    }

    /// <summary>Publishes the zoom, the visible area and the template scope as the <see cref="DesignView"/> context item.</summary>
    public void PublishView()
    {
        RenderViewport? v = shownViewport;
        Rect area = v is null ? Rect.Empty : new Rect(v.ScrollX, v.ScrollY, v.Width / v.Zoom, v.Height / v.Zoom);
        Model.SetView(v?.Zoom ?? 1, area, TemplateScope, TemplateProperty);
    }

    /// <summary>Shows the menus of the element at a path again (after a reload; Phase 16q).</summary>
    public void ShowMenusAt(int[] path)
    {
        if (WpfNT.Designer.Server.SurfaceHost.TemplateScope.AtPath(document, path) is { } element)
        {
            root.UpdateLayout();
            menus.ShowFor(element.Index, live);
        }
    }

    /// <summary>An element's bounds in root coordinates: in an open menu (Phase 16q) or in the document.</summary>
    public Rect BoundsOf(FrameworkElement element) => menus.LayerBounds(element) ?? LayoutCapture.BoundsIn(element, root);

    private readonly ViewState viewState = new();
    private Dictionary<int, FrameworkElement> parts = [];

    // The loaded objects on the surface become live elements; also after a design-time view (a tab shown) brings more.
    private void AddLive()
    {
        foreach ((object instance, XamlElement element) in load.Nodes)
        {
            if (instance is FrameworkElement fe && (fe == root || root.IsAncestorOf(fe)) && !live.ContainsKey(element.Index))
            {
                live[element.Index] = fe;
            }
        }
    }

    /// <summary>Gets the design-time view state (Phase 16c) as element paths in the model's current document.</summary>
    public HostViewState[] ViewState => viewState.Export();

    /// <summary>
    /// Shows the server's copy of the design-time view state (after a host restart), keeping the entries that still fit
    /// this document. Its paths belong to <paramref name="fromText"/> (null: this text); the elements are followed from
    /// there. Returns whether the view changed.
    /// </summary>
    public bool ApplyViewState(HostViewState[] states, string? fromText)
    {
        XamlDocument? from = null;
        if (fromText is not null && fromText != document.Text)
        {
            try
            {
                from = XamlDocument.Parse(fromText);
            }
            catch (XamlSyntaxException)
            {
                return false; // the paths belong to a text that cannot be read: nothing is shown
            }
        }

        return ApplyViewState(states, from);
    }

    /// <summary>Shows the design-time view state of the design this one reloads (Phase 16c), following its elements to this text.</summary>
    public bool CarryViewState(HostDesign previous) => ApplyViewState(previous.ViewState, previous.Model.Document);

    // States whose paths are in another text of the document (from), or in this one (null).
    private bool ApplyViewState(HostViewState[] states, XamlDocument? from)
    {
        bool changed = viewState.Apply(states, document, from, Model, index =>
        {
            root.UpdateLayout();
            AddLive();
            return live.GetValueOrDefault(index);
        });
        if (changed)
        {
            root.UpdateLayout();
            AddLive();
        }

        return changed;
    }

    // The live elements of model items and their parents (load indexes), whose view states a designer action may change.
    private Dictionary<int, FrameworkElement> LiveOf(IEnumerable<ModelItem> items)
    {
        var found = new Dictionary<int, FrameworkElement>();
        foreach (ModelItem? item in items.SelectMany(i => new[] { i, i.Parent }))
        {
            if (item is XamlModelItem { LoadIndex: >= 0 } x && live.TryGetValue(x.LoadIndex, out FrameworkElement? fe))
            {
                found[x.LoadIndex] = fe;
            }
        }

        return found;
    }

    // Keeps the view states a designer action changed on the elements it worked on and their parents (Phase 16c).
    private void RecordViewState(Dictionary<(int Index, string Kind), string> before, IEnumerable<ModelItem> touched)
    {
        root.UpdateLayout();
        AddLive();
        viewState.Record(before, live, Model, LiveOf(touched).Keys);
    }

    /// <summary>Gets the Control whose template the designer edits (Phase 15g), or null.</summary>
    public int? TemplateScope { get; private set; }

    /// <summary>Gets the parts of the template being edited: template element index to the live part.</summary>
    public IReadOnlyDictionary<int, FrameworkElement> TemplateParts => parts;

    /// <summary>
    /// Enters a Control's template (Phase 15g): its template's elements become live elements of this design, so the
    /// layout, the property grid and the commands see them. Returns an error for people, or null.
    /// </summary>
    public string? EnterTemplate(int index) => EnterTemplate(index, null);

    /// <summary>
    /// Enters a Control's template or, with <paramref name="property"/>, one of its additional templates (Phase 16q):
    /// a DataTemplate (ItemTemplate on the first item, a sample item of the design-time data when there is none;
    /// ContentTemplate; HeaderTemplate) or the ItemsPanel. Returns an error for people, or null.
    /// </summary>
    public string? EnterTemplate(int index, string? property)
    {
        LeaveTemplate();
        menus.Close(live);
        if (property is not null && property != "Template")
        {
            return EnterAdditionalTemplate(index, property);
        }

        if (index >= 0 && index < document.Elements.Count && document.Elements[index].LocalName == "ControlTemplate" && !live.ContainsKey(index))
        {
            return EnterPreview(index);
        }

        if (index < 0 || index >= document.Elements.Count || !live.TryGetValue(index, out FrameworkElement? element) || element is not Control control)
        {
            return "Only a Control on the surface has a template to edit.";
        }

        XamlElement? template = WpfNT.Designer.Server.SurfaceHost.TemplateScope.FindTemplate(document, document.Elements[index]);
        if (template is null)
        {
            return $"The template of this {control.GetType().Name} is not in this document. Use Edit Template > Edit a Copy first.";
        }

        Dictionary<int, FrameworkElement> mapped = WpfNT.Designer.Server.SurfaceHost.TemplateScope.MapParts(template, control, IsFrameworkElement);
        if (mapped.Count == 0)
        {
            return "The template has no parts on the surface.";
        }

        foreach ((int part, FrameworkElement fe) in mapped)
        {
            live.TryAdd(part, fe);
        }

        parts = mapped;
        TemplateScope = index;
        return null;
    }

    /// <summary>Returns to the document: the template's parts are no longer live elements.</summary>
    public void LeaveTemplate()
    {
        foreach (int part in parts.Keys)
        {
            live.Remove(part);
        }

        if (TemplatePreview is not null && TemplateScope is int scope)
        {
            live.Remove(scope);
            if (root is Border frame)
            {
                frame.Child = previewReplaced;
                (frame.Background, frame.BorderBrush, frame.BorderThickness) = placeholderLook;
            }
        }

        parts = [];
        TemplateScope = null;
        TemplateProperty = null;
        TemplatePreview = null;
        previewReplaced = null;
        sampleUndo?.Invoke();
        sampleUndo = null;
    }

    /// <summary>Gets the template property being edited (Phase 16q: ItemTemplate, ItemsPanel, ...), or null for the Template.</summary>
    public string? TemplateProperty { get; private set; }

    // Takes the sample item out again (Phase 16q), when entering an ItemTemplate added one.
    private Action? sampleUndo;

    private string? EnterAdditionalTemplate(int index, string property)
    {
        if (index < 0 || index >= document.Elements.Count || !live.TryGetValue(index, out FrameworkElement? element) || element is not Control control)
        {
            return "Only a Control on the surface has templates to edit.";
        }

        if (!DesignCommands.AdditionalTemplates(control.GetType()).Contains(property))
        {
            return $"A {control.GetType().Name} has no {property} to edit.";
        }

        XamlElement? template = WpfNT.Designer.Server.SurfaceHost.TemplateScope.FindPropertyTemplate(document, document.Elements[index], property);
        if (template is null)
        {
            return $"The {property} of this {control.GetType().Name} is not in this document. Use Edit Additional Templates > Edit a Copy or Create Empty first.";
        }

        FrameworkElement? liveRoot;
        Func<string, FrameworkElement?> findName;
        if (property == "ItemsPanel")
        {
            control.ApplyTemplate();
            control.UpdateLayout();
            liveRoot = Descendants(control).OfType<Panel>().FirstOrDefault(p => p.IsItemsHost);
            findName = _ => null;
        }
        else
        {
            var dataTemplate = control.GetValue(PropertyOf(control.GetType(), property)) as DataTemplate;
            FrameworkElement scope = control;
            if (property == "ItemTemplate" && control is ItemsControl items)
            {
                if (items.Items.Count == 0)
                {
                    AddSampleItem(items, template);
                }

                items.UpdateLayout();
                scope = items.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement ?? control;
                if (scope == control)
                {
                    LeaveTemplate();
                    return "The ItemTemplate has no item to show: give the control items or design-time data (d:ItemsSource) first.";
                }
            }

            control.UpdateLayout();
            ContentPresenter? presenter = dataTemplate is null ? null
                : Descendants(scope).Prepend(scope).OfType<ContentPresenter>().FirstOrDefault(p => p.ContentTemplate == dataTemplate && VisualTreeHelper.GetChildrenCount(p) > 0);
            liveRoot = presenter is null ? null : VisualTreeHelper.GetChild(presenter, 0) as FrameworkElement;
            findName = name => presenter is null ? null : dataTemplate!.FindName(name, presenter) as FrameworkElement;
        }

        Dictionary<int, FrameworkElement> mapped = liveRoot is null ? [] : WpfNT.Designer.Server.SurfaceHost.TemplateScope.MapParts(template, liveRoot, findName, IsFrameworkElement);
        if (mapped.Count == 0)
        {
            bool ownContainers = property == "ItemTemplate" && control is ItemsControl { Items.Count: > 0 } withItems && withItems.Items[0] is UIElement;
            LeaveTemplate();
            return ownContainers
                ? $"The items of this {control.GetType().Name} are elements, which do not use the ItemTemplate: give it data (ItemsSource or d:ItemsSource) to see the template."
                : $"The {property} has no parts on the surface.";
        }

        foreach ((int part, FrameworkElement fe) in mapped)
        {
            live.TryAdd(part, fe);
        }

        parts = mapped;
        TemplateScope = index;
        TemplateProperty = property;
        return null;
    }

    // An ItemsControl without items gets one item of the design-time data's item type while its ItemTemplate is edited
    // (Phase 16q), as Visual Studio shows a sample item; the source is not touched.
    private void AddSampleItem(ItemsControl items, XamlElement template)
    {
        XamlElement? inside = template.Elements.FirstOrDefault(e => !e.IsPropertyElement);
        Type? itemType = (inside is null ? null : DataBindings.ContextOf(Model.ItemFor(inside), path).Type)
            ?? (load.Nodes.TryGetValue(items, out XamlElement? owner) ? DataBindings.ItemsSourceItemType(Model.ItemFor(owner), path) : null);
        if (itemType is null || itemType.IsAbstract || itemType.GetConstructor(Type.EmptyTypes) is null)
        {
            return;
        }

        object sample;
        try
        {
            sample = Activator.CreateInstance(itemType)!;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return;
        }

        if (items.ItemsSource is null)
        {
            items.Items.Add(sample);
            sampleUndo = () => items.Items.Remove(sample);
            return;
        }

        object local = items.ReadLocalValue(ItemsControl.ItemsSourceProperty);
        items.ItemsSource = new[] { sample };
        sampleUndo = () =>
        {
            if (local is System.Windows.Data.BindingExpressionBase expression)
            {
                System.Windows.Data.BindingOperations.SetBinding(items, ItemsControl.ItemsSourceProperty, expression.ParentBindingBase);
            }
            else if (local == DependencyProperty.UnsetValue)
            {
                items.ClearValue(ItemsControl.ItemsSourceProperty);
            }
            else
            {
                items.SetValue(ItemsControl.ItemsSourceProperty, local);
            }
        };
    }

    private static DependencyProperty PropertyOf(Type type, string name)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            if (t.GetField(name + "Property", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)?.GetValue(null) is DependencyProperty dp)
            {
                return dp;
            }
        }

        throw new ArgumentException($"{type.Name} has no {name} property.");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (DependencyObject d in Descendants(child))
            {
                yield return d;
            }
        }
    }

    /// <summary>
    /// Gets the control that shows the template being edited in a document that has no visual of its own (a resource
    /// dictionary or App.xaml; Phase 15h), or null. It stands for the ControlTemplate element in the layout.
    /// </summary>
    public FrameworkElement? TemplatePreview { get; private set; }

    private UIElement? previewReplaced;
    private (System.Windows.Media.Brush? Background, System.Windows.Media.Brush? Border, Thickness Thickness) placeholderLook;

    // A ControlTemplate of a document that shows no visual (a resource dictionary, App.xaml): a control of its target
    // type uses it, in place of the placeholder, as Visual Studio previews a template in its resource dictionary.
    private string? EnterPreview(int index)
    {
        XamlElement template = document.Elements[index];
        if (root is not Border frame || !(document.Root.LocalName is "Application" or "ResourceDictionary" || load.RootInstance is not FrameworkElement))
        {
            return "Edit the template through a control that uses it (Edit Template > Edit Current).";
        }

        Dictionary<string, object> resources;
        string? problem;
        (resources, problem) = WpfNT.Designer.Server.SurfaceHost.TemplateScope.Resources(document, load, path);
        if (problem is not null)
        {
            return problem;
        }

        (Control? preview, string? error) = WpfNT.Designer.Server.SurfaceHost.TemplateScope.Preview(document, template, resources);
        if (preview is null)
        {
            return error;
        }

        previewReplaced = frame.Child;
        placeholderLook = (frame.Background, frame.BorderBrush, frame.BorderThickness);
        frame.Background = System.Windows.Media.Brushes.White;
        frame.BorderThickness = new Thickness(0);
        frame.Child = new Border { Padding = new Thickness(24), Child = preview };
        root.UpdateLayout();
        Dictionary<int, FrameworkElement> mapped = WpfNT.Designer.Server.SurfaceHost.TemplateScope.MapParts(template, preview, IsFrameworkElement);
        if (mapped.Count == 0)
        {
            frame.Child = previewReplaced;
            (frame.Background, frame.BorderBrush, frame.BorderThickness) = placeholderLook;
            previewReplaced = null;
            return "The template has no parts to show.";
        }

        live[index] = preview;
        foreach ((int part, FrameworkElement fe) in mapped)
        {
            live.TryAdd(part, fe);
        }

        parts = mapped;
        TemplateScope = index;
        TemplatePreview = preview;
        return null;
    }

    /// <summary>The scope's element path, which survives edits inside the template (<see cref="SurfaceHost.TemplateScope.PathOf"/>).</summary>
    public int[]? TemplateScopePath => TemplateScope is int index ? WpfNT.Designer.Server.SurfaceHost.TemplateScope.PathOf(document.Elements[index]) : null;

    /// <summary>Enters the template of the control at a path again (after a reload); returns whether it could.</summary>
    public bool EnterTemplate(int[] path, string? property = null) =>
        WpfNT.Designer.Server.SurfaceHost.TemplateScope.AtPath(document, path) is { } control && EnterTemplate(control.Index, property) is null;

    private bool IsFrameworkElement(XamlElement element)
    {
        try
        {
            return typeof(FrameworkElement).IsAssignableFrom(Model.ItemFor(element).ItemType);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }

    public FeatureHost Features { get; }

    public EditingContext Context { get; }

    public XamlModelService Model { get; }

    public DesignCommands Commands { get; }

    /// <summary>
    /// Whether the element at <paramref name="index"/> takes each toolbox item: the items' <c>[ToolboxItemFilter]</c>s
    /// against the element's (ToolboxRules.Supports); where a <c>Custom</c> filter leaves it to the designer, the
    /// element's parent adapter answers. A type that does not resolve is not refused here.
    /// </summary>
    public bool[] ToolboxSupport(int index, HostTypeRef[] types)
    {
        XamlModelItem context = Model.ItemAt(Math.Clamp(index, 0, Model.Document.Elements.Count - 1));
        System.ComponentModel.ToolboxItemFilterAttribute[] designer = Editing.ToolboxRules.FiltersOf(context.ItemType);
        return [.. types.Select(t =>
        {
            Type type;
            try
            {
                type = ResolveType(t.Namespace, t.Name);
            }
            catch (ArgumentException)
            {
                return true;
            }

            return Editing.ToolboxRules.Supports(designer, Editing.ToolboxRules.FiltersOf(type)) ?? Commands.CanParent(context, type);
        })];
    }

    /// <summary>Gets the text the live tree was loaded from (the model moves on with edits until the next reload).</summary>
    public XamlDocument LoadedDocument => document;

    /// <summary>Gets the document's <c>x:Class</c>, if it has one.</summary>
    public string? XClass => document.Root.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Class", StringComparison.Ordinal))?.Value;

    /// <summary>
    /// The designer shadows <c>Visibility</c>: elements whose source sets it to Hidden or Collapsed are shown on the
    /// surface while <paramref name="show"/> is true (the default), and get their source value otherwise. Only the live
    /// view changes; the source and the property grid keep the written value. Returns whether anything changed.
    /// </summary>
    // The elements a move hides (transparent) while it lasts, with the Opacity each had set locally (unset: none).
    private readonly Dictionary<FrameworkElement, object> dragHidden = [];

    /// <summary>
    /// Makes the elements a move drags transparent while it lasts, so they are not seen in their places as well as where
    /// the client draws them (Opacity, not Visibility: the layout stays as it is); first draws again those hidden before.
    /// An element whose Opacity is bound is left as it is. Returns whether the view changed.
    /// </summary>
    public bool HideForDrag(IReadOnlyList<int> indexes)
    {
        bool changed = dragHidden.Count > 0;
        foreach ((FrameworkElement element, object local) in dragHidden)
        {
            if (local == DependencyProperty.UnsetValue)
            {
                element.ClearValue(UIElement.OpacityProperty);
            }
            else
            {
                element.SetValue(UIElement.OpacityProperty, local);
            }
        }

        dragHidden.Clear();
        foreach (int index in indexes)
        {
            if (live.TryGetValue(index, out FrameworkElement? element) && !dragHidden.ContainsKey(element)
                && element.ReadLocalValue(UIElement.OpacityProperty) is var local && local is not Expression)
            {
                dragHidden[element] = local;
                element.Opacity = 0;
                changed = true;
            }
        }

        return changed;
    }

    public bool ShowHidden(bool show)
    {
        bool changed = false;
        foreach ((int index, FrameworkElement element) in live)
        {
            if (index < 0 || index >= document.Elements.Count)
            {
                continue;
            }

            // d:IsHidden (Phase 16m) wins: the element stays collapsed however Visibility is written.
            if (XamlLoader.IsDesignFlagSet(document.Elements[index], "IsHidden"))
            {
                continue;
            }

            // A d:Visibility value (Phase 16p) is what the surface shows in place of the real one.
            XamlElement node = document.Elements[index];
            Visibility? written = (XamlLoader.DesignOverrideAttribute(node, "Visibility") ?? node.Attribute("Visibility"))?.Value.Trim() switch
            {
                "Hidden" => Visibility.Hidden,
                "Collapsed" => Visibility.Collapsed,
                _ => null,
            };
            if (written is { } hidden)
            {
                Visibility shown = show ? Visibility.Visible : hidden;
                if (element.Visibility != shown)
                {
                    element.Visibility = shown;
                    changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>Runs an edit command; failures of extension code are collected while it runs.</summary>
    public HostResponse Run(long id, HostEdit edit)
    {
        if (InheritedRefusal(edit) is { } refusal)
        {
            return new HostResponse { Id = id, Ok = true, Error = refusal };
        }

        var failures = new List<FeatureFailure>();
        Features.Failed += failures.Add;
        try
        {
            CommandResult result = edit.Kind switch
            {
                HostEditKind.Move => Commands.Move(Placements(edit), edit.Target),
                HostEditKind.Resize => Commands.Resize(Placements(edit)),
                HostEditKind.Add => WithValues($"Add {edit.TypeName}", edit, () => ReplacingText(edit.ReplaceContent, () => AddSized(edit)), result => result.Selection),
                HostEditKind.SetProperties => InScope(edit.Values.Length == 1 ? $"Set {edit.Values[0].Name}" : $"Set {edit.Values.Length} properties", [.. edit.Indexes.Select(Model.ItemAt)], items =>
                {
                    foreach (HostPropertyValue v in edit.Values)
                    {
                        PropertyGrid.Set(items, Features, v.Name, v.Text);
                    }
                }),
                HostEditKind.Invoke => Invoke(edit.Target ?? -1, edit.ActionId ?? string.Empty),
                HostEditKind.MenuCommand => RunMenuItem(edit.Indexes, edit.ActionId ?? string.Empty),
                HostEditKind.PropertyCommand => InScope($"Set {edit.Name}", [.. edit.Indexes.Select(Model.ItemAt)], items =>
                {
                    string name = edit.Name ?? string.Empty;
                    switch (edit.Text)
                    {
                        case "local":
                            PropertyCommands.ConvertToLocal(items, Features, name);
                            break;
                        case "new":
                            PropertyCommands.New(items, Features, name, PropertyCommands.ResolveTypeId(edit.TypeName ?? string.Empty, [])
                                ?? throw new ArgumentException($"'{edit.TypeName}' is not a type the designer knows."));
                            break;
                        case "transform":
                            PropertyCommands.SetTransform(items, Features, name, [.. edit.Values.Select(v => (v.Name, v.Text))]);
                            break;
                        default:
                            throw new ArgumentException($"'{edit.Text}' is not a property command.");
                    }
                }),
                HostEditKind.SetProperty => InScope($"Set {edit.Name}", [.. edit.Indexes.Select(Model.ItemAt)], items => PropertyGrid.Set(items, Features, edit.Name ?? string.Empty, edit.Text, edit.IsMarkup)),
                HostEditKind.GridTrack => InScope(edit.Track!.Action switch
                {
                    "insert" or "insertBefore" or "insertAfter" => "Add ",
                    "remove" or "delete" => "Remove ",
                    "moveBefore" or "moveAfter" => "Move ",
                    "setKind" => "Change size of ",
                    _ => "Resize ",
                } + (edit.Track.Rows ? "row" : "column"), [Model.ItemAt(edit.Target ?? -1)], items =>
                {
                    if (!items[0].ItemType.IsAssignableTo(typeof(Grid)))
                    {
                        throw new ArgumentException($"{items[0].ItemType.Name} is not a Grid.");
                    }

                    HostTrack t = edit.Track;
                    _ = t.Action switch
                    {
                        "insert" => WpfNT.Designer.Design.GridTracks.Insert(items[0], t.Rows, t.Position),
                        "remove" or "delete" => Run(() => WpfNT.Designer.Design.GridTracks.Remove(items[0], t.Rows, t.Index)),
                        "setKind" => Run(() => WpfNT.Designer.Design.GridTracks.SetSizeKind(items[0], t.Rows, t.Index, t.SizeKind ?? string.Empty)),
                        "insertBefore" => WpfNT.Designer.Design.GridTracks.InsertAt(items[0], t.Rows, t.Index, after: false),
                        "insertAfter" => WpfNT.Designer.Design.GridTracks.InsertAt(items[0], t.Rows, t.Index, after: true),
                        "moveBefore" => Run(() => WpfNT.Designer.Design.GridTracks.Move(items[0], t.Rows, t.Index, -1)),
                        "moveAfter" => Run(() => WpfNT.Designer.Design.GridTracks.Move(items[0], t.Rows, t.Index, 1)),
                        "resize" => Run(() => WpfNT.Designer.Design.GridTracks.Resize(items[0], t.Rows, t.Index, t.Size)),
                        _ => throw new ArgumentException($"'{t.Action}' is not a Grid track action."),
                    };
                }),
                HostEditKind.Reparent => WithValues("Move", edit, () => Commands.Reparent(edit.Indexes, edit.Target ?? -1, edit.Position ?? 0), result => result.Selection),
                HostEditKind.DesignFlag => InScope("Change design-time flags", [.. edit.Indexes.Select(Model.ItemAt)], items =>
                {
                    foreach (HostPropertyValue flag in edit.Values)
                    {
                        DesignFlags.Set(Model, items, flag.Name, flag.Text is not null);
                    }
                }),
                HostEditKind.DesignTimeValue => InScope($"Set design-time {edit.Name}", [.. edit.Indexes.Select(Model.ItemAt)], items =>
                    DesignTimeValues.Set(Model, items, edit.Name ?? string.Empty, edit.Text)),
                HostEditKind.SetDesignSize => InScope("Set design size", [Model.ItemAt(0)], _ =>
                {
                    double[]? size = edit.Text?.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    DesignSize.Set(Model, size?[0], size?[1]);
                }),
                HostEditKind.SetSnapLines => InScope(edit.Items.Length == 0 ? "Set snap lines" : "Move snap line", [.. edit.Indexes.Select(Model.ItemAt)], _ =>
                {
                    if (edit.Items.Length > 0)
                    {
                        Commands.Move(Placements(edit), null);
                    }

                    SnapLineWriter.Set(Model, edit.Text);
                }),
                HostEditKind.SetDataContext => InScope("Set design-time data context", [Model.ItemAt(edit.Target ?? -1)], items =>
                    DataBindings.SetDesignContext(items[0], string.IsNullOrEmpty(edit.TypeName) ? null : ResolveType(edit.TypeNamespace, edit.TypeName))),
                HostEditKind.AddBound => AddBound(edit),
                HostEditKind.Arrange => Arrange(edit),
                HostEditKind.Resource => CreateResource(edit),
                HostEditKind.ApplyResource => ApplyResource(edit),
                HostEditKind.Pin => InScope("Change alignment", [Model.ItemAt(edit.Target ?? -1)], items => WpfNT.Designer.Design.AlignmentPins.Toggle(items[0], edit.Name ?? string.Empty)),
                HostEditKind.SetEvent => InScope($"Handle {edit.Name}", [Model.ItemAt(edit.Target ?? -1)], items =>
                {
                    if (items[0].ItemType.GetEvent(edit.Name ?? string.Empty) is null)
                    {
                        throw new ArgumentException($"{items[0].ItemType.Name} has no event '{edit.Name}'.");
                    }

                    items[0].SetAttributeText(edit.Name!, edit.Text);
                }),
                HostEditKind.CopyTo => Commands.CopyTo(
                    [.. edit.Paste.Select((p, i) => (p.Markup, edit.Indexes[i], p.Bounds is { Length: 4 } b ? new Rect(b[0], b[1], b[2], b[3]) : throw new ArgumentException("A copy needs its bounds.")))],
                    edit.Target),
                HostEditKind.Paste => Commands.Paste(
                    [.. edit.Paste.Select(p => (p.Markup, p.Bounds is { Length: 4 } b ? new Rect(b[0], b[1], b[2], b[3]) : (Rect?)null))],
                    edit.Target ?? 0),
                _ => throw new ArgumentOutOfRangeException(nameof(edit), edit.Kind, "Unknown edit."),
            };
            (string? text, int[]? selection) = Saved(result.Commit?.After, [.. result.Selection]);
            return new HostResponse
            {
                Id = id,
                Ok = true,
                Text = text,
                Description = result.Commit?.Description,
                Selection = selection,
                ResourceKey = edit.Kind is HostEditKind.Resource or HostEditKind.ApplyResource ? lastResourceKey : null,
                ResourceMarkup = edit.Kind == HostEditKind.Resource ? lastResourceMarkup : null,
                Failures = Failures(failures),

                // A smart-tag command that changed no source may have changed the live view (design-time state).
                ViewChanged = result.Commit is null && edit.Kind == HostEditKind.Invoke,
            };
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // The edit is not possible (for example a type without an XML namespace): refused, nothing changed.
            return new HostResponse { Id = id, Ok = true, Error = e.Message, Failures = Failures(failures) };
        }
        finally
        {
            Features.Failed -= failures.Add;
        }
    }

    // The key of the resource the last Resource edit created, and its markup when it goes to another file.
    private string? lastResourceKey;
    private string? lastResourceMarkup;

    // Edit Style / Edit Template / Convert to New Resource (Phase 15b).
    private CommandResult CreateResource(HostEdit edit)
    {
        HostResourceEdit r = edit.Resource ?? throw new ArgumentException("No resource to create.");
        int index = edit.Target ?? -1;
        IReadOnlySet<string>? external = r.ExternalKeys is null ? null : new HashSet<string>(r.ExternalKeys, StringComparer.Ordinal);
        (CommandResult result, string? key, string? markup) = r.Kind == "convert"
            ? Commands.ConvertToResource(index, r.Property ?? throw new ArgumentException("Name the property to convert."), r.Key, external, r.Owner)
            : Commands.CreateStyleResource(index, r.Kind, r.Key, r.ApplyToAll, external, r.Kind.StartsWith("template", StringComparison.Ordinal) ? r.Property : null, r.SourceMarkup, r.Owner);
        lastResourceKey = key;
        lastResourceMarkup = markup;
        return result;
    }

    // A resource dropped on an element from the Resources panel (Phase 16s): what the key finds from the element on the
    // surface (its own, its ancestors', App.xaml's resources) decides the property. A brush sets Background, or Fill for a
    // Shape; a style sets Style when its TargetType fits. Anything else is refused, as is an element without the property.
    private CommandResult ApplyResource(HostEdit edit)
    {
        XamlModelItem item = Model.ItemAt(edit.Target ?? -1);
        string key = edit.Name ?? string.Empty;
        if (!WpfNT.Designer.Server.Editing.ResourcePanel.IsValidKey(key))
        {
            throw new ArgumentException($"'{key}' cannot be written as a StaticResource key.");
        }

        var live = item.View?.PlatformObject as FrameworkElement ?? throw new InvalidOperationException($"{item.ItemType.Name} is not on the surface.");
        object? value = live.TryFindResource(key);
        string property;
        switch (value)
        {
            case null:
                throw new ArgumentException($"'{key}' is not a resource in scope of {item.ItemType.Name}.");
            case System.Windows.Media.Brush:
                property = typeof(System.Windows.Shapes.Shape).IsAssignableFrom(item.ItemType) ? "Fill"
                    : item.ItemType.GetProperty("Background") is { } background && background.PropertyType.IsAssignableFrom(typeof(System.Windows.Media.Brush)) ? "Background"
                    : throw new ArgumentException($"{item.ItemType.Name} has neither a Background nor a Fill.");
                break;
            case Style style:
                if (style.TargetType is { } target && !target.IsAssignableFrom(item.ItemType))
                {
                    throw new ArgumentException($"The style '{key}' is for {target.Name}, not {item.ItemType.Name}.");
                }

                property = "Style";
                break;
            default:
                throw new ArgumentException($"'{key}' is a {value.GetType().Name}: only brushes and styles can be dropped on an element.");
        }

        lastResourceKey = property;
        return InScope($"Set {property}", [item], items => items[0].Properties[property].SetValue($"{{{WpfNT.Designer.Server.Editing.ResourcePanel.WpfQualifier(item.Element)}StaticResource {key}}}"));
    }

    // The context menu's layout commands (Phase 15a).
    private CommandResult Arrange(HostEdit edit)
    {
        string command = edit.Name ?? string.Empty;
        int colon = command.IndexOf(':', StringComparison.Ordinal);
        string verb = colon < 0 ? command : command[..colon];
        string argument = colon < 0 ? string.Empty : command[(colon + 1)..];
        return verb switch
        {
            "order" => Commands.Order(edit.Indexes, argument),
            "align" => Commands.Align(edit.Indexes, argument),
            "size" => Commands.MakeSameSize(edit.Indexes, argument),
            "reset" => Commands.ResetLayout(edit.Indexes, argument),
            "group" => Commands.Group(edit.Indexes, DesignCommands.GroupContainers.FirstOrDefault(t => t.Name == edit.TypeName)
                ?? throw new ArgumentException($"'{edit.TypeName}' is not a container for Group Into.")),
            "margin" when argument.Split(',') is [string x, string y] => Commands.NudgeMargin(edit.Indexes,
                double.Parse(x, System.Globalization.CultureInfo.InvariantCulture), double.Parse(y, System.Globalization.CultureInfo.InvariantCulture)),
            "ungroup" => Commands.Ungroup(edit.Indexes.Length == 1 ? edit.Indexes[0] : throw new ArgumentException("Select one container to ungroup.")),
            _ => throw new ArgumentException($"'{command}' is not a layout command."),
        };
    }

    // ------------------------------------------------------------ property grid

    public HostResponse Properties(long id, int[] indexes, bool withEvents)
    {
        (PropertyRow[] rows, EventRow[] events) = PropertyGrid.List([.. indexes.Select(Model.ItemAt)], Features, withEvents);
        // Category editors (Phase 16d) edit one component.
        CategoryEditorRow[] editors = indexes.Length == 1 ? PropertyGrid.CategoryEditors(Model.ItemAt(indexes[0]), Features, rows.Select(r => (r.Name, r.Category))) : [];
        return new HostResponse
        {
            Id = id,
            Ok = true,
            Properties = [.. rows.Select(r => new HostProperty(r.Name, r.Category, r.Type, r.DisplayValue, r.IsReadOnly, r.ValueSource, r.HasEditor, r.StandardValues, r.IsBindable, r.Markup, r.ObjectIndex, r.ObjectType, r.CanCreate, r.IsSet,
                r.ExtendedEditor, editors.FirstOrDefault(e => e.Category == r.Category && e.Properties.Contains(r.Name))?.Id))],
            Events = [.. events.Select(e => new HostEvent(e.Name, e.Category, e.Handler))],
            CategoryEditors = editors.Length == 0 ? null : [.. editors.Select(e => new HostCategoryEditor(e.Id, e.Category, e.Title))],
        };
    }

    /// <summary>
    /// A data binding query (Phase 9d): the members at a path of the data context an element sees, or of a source
    /// element's own type (bindings by ElementName or to Self).
    /// </summary>
    /// <summary>
    /// The keyed resources in scope of an element (converters for the binding editor): the document's, nearest first,
    /// then the application's (Phase 16g): App.xaml's own, then those of the dictionaries merged into them (the last
    /// merged first, as lookups go), each with the file it is defined in. A key hidden by a nearer one is left out.
    /// </summary>
    /// <remarks>With <paramref name="includeSystem"/>, the system resources that fit the property follow (Phase 16n).</remarks>
    public HostResponse BindingResources(long id, int index, string? propertyName = null, bool includeSystem = false, string? applicationPath = null)
    {
        XamlModelItem item = Model.ItemAt(index);
        Type? type = string.IsNullOrEmpty(propertyName) ? null
            : PropertyGrid.Resolve(item, Features, propertyName)?.Type ?? item.ItemType.GetProperty(propertyName)?.PropertyType ?? typeof(void);
        List<HostResource> resources = [.. DataBindings.Resources(item, type).Select(r => new HostResource(r.Key, r.TypeName, r.IsConverter))];
        var seen = new HashSet<string>(resources.Select(r => r.Key), StringComparer.Ordinal);
        if (applicationPath is not null && Application.Current?.Resources is { } application)
        {
            AddApplicationResources(application, Path.GetFileName(applicationPath), type, seen, resources);
        }

        if (includeSystem && type != typeof(void))
        {
            resources.AddRange(PropertyCommands.SystemResources(item, type).Select(r => new HostResource(r.Key, r.TypeName, false, Markup: r.Markup)));
        }

        return new() { Id = id, Ok = true, Binding = new HostBindingResult { Resources = [.. resources] } };
    }

    private static void AddApplicationResources(ResourceDictionary dictionary, string source, Type? assignableTo, HashSet<string> seen, List<HostResource> resources)
    {
        foreach (object key in dictionary.Keys)
        {
            if (key is not string name || seen.Contains(name))
            {
                continue;
            }

            object? value;
            try
            {
                value = dictionary[key];
            }
            catch (Exception e) when (e is XamlParseException or InvalidOperationException or ArgumentException or NullReferenceException)
            {
                continue; // a resource that cannot be created is no candidate
            }

            if (value is null || (assignableTo is not null && !(Nullable.GetUnderlyingType(assignableTo) ?? assignableTo).IsInstanceOfType(value)))
            {
                continue;
            }

            seen.Add(name);
            resources.Add(new HostResource(name, value.GetType().Name, value is System.Windows.Data.IValueConverter, Source: source));
        }

        foreach (ResourceDictionary merged in dictionary.MergedDictionaries.Reverse())
        {
            string file = merged.Source is { } uri ? Path.GetFileName(uri.IsAbsoluteUri ? uri.LocalPath : uri.OriginalString) : source;
            AddApplicationResources(merged, file, assignableTo, seen, resources);
        }
    }

    /// <summary>The types "New" offers for a property of an element (Phase 16n).</summary>
    public HostResponse NewTypes(long id, int index, string name, IEnumerable<System.Reflection.Assembly> assemblies) => new()
    {
        Id = id,
        Ok = true,
        NewTypes = [.. PropertyCommands.NewTypes(Model.ItemAt(index), Features, name, assemblies).Select(t => new HostNewType(t.TypeId, t.Name))],
    };

    public HostResponse BindingMembers(long id, int index, string memberPath, int? sourceIndex, string? ancestorType = null, int ancestorLevel = 1, string? resourceKey = null)
    {
        Type? root;
        HostBindingResult result;
        if (ancestorType is not null)
        {
            // A RelativeSource FindAncestor binding (Phase 16q): the type of that ancestor in the live tree.
            root = AncestorOf(index, ancestorType, ancestorLevel) ?? throw new InvalidOperationException($"The element has no {ancestorType} above it on the surface.");
            result = new HostBindingResult { ContextType = root.FullName, Source = "ancestor", DeclaredOn = -1 };
        }
        else if (resourceKey is not null)
        {
            // A Source={StaticResource key} binding (Phase 16q): the resource's object, as the element finds it.
            object? resource = live.TryGetValue(index, out FrameworkElement? element) ? element.TryFindResource(resourceKey) : DocumentRoot.TryFindResource(resourceKey);
            root = resource?.GetType() ?? throw new InvalidOperationException($"The element finds no resource '{resourceKey}'.");
            result = new HostBindingResult { ContextType = root.FullName, Source = "resource", DeclaredOn = -1 };
        }
        else if (sourceIndex is int source)
        {
            root = Model.ItemAt(source).ItemType;
            result = new HostBindingResult { ContextType = root.FullName, Source = "element", DeclaredOn = source };
        }
        else
        {
            DataContextInfo context = DataBindings.ContextOf(Model.ItemAt(index), path);
            root = context.Type;
            result = new HostBindingResult { ContextType = root?.FullName, Source = context.Source, DeclaredOn = context.DeclaredOn };
        }

        Type? at = root is null ? null : DataBindings.TypeAt(root, memberPath);
        BindingMember[] members = at is null ? [] : DataBindings.Members(at);
        return new HostResponse
        {
            Id = id,
            Ok = true,
            Binding = result with
            {
                PathType = at is null ? null : FriendlyName(at),
                Members = [.. members.Select(m => new HostBindingMember(m.Name, m.TypeName, m.Kind, m.ItemTypeName, m.IsReadOnly))],
            },
        };
    }

    private FrameworkElement DocumentRoot => root;

    // The type of the level-th ancestor of an element whose type (or a base type) has the name (an optional prefix is
    // ignored): up the live tree to the document's root; else up the XAML (the surface's root may stand in for a Window).
    private Type? AncestorOf(int index, string typeName, int level)
    {
        string name = typeName[(typeName.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
        level = Math.Max(1, level);
        bool Matches(Type t)
        {
            for (Type? b = t; b is not null; b = b.BaseType)
            {
                if (b.Name == name || b.FullName == name)
                {
                    return true;
                }
            }

            return false;
        }

        int found = 0;
        if (live.TryGetValue(index, out FrameworkElement? element) && element != root)
        {
            for (DependencyObject? p = Up(element); p is not null; p = p == root ? null : Up(p))
            {
                if (Matches(p.GetType()) && ++found == level)
                {
                    return p.GetType();
                }
            }
        }

        found = 0;
        for (XamlElement? e = index < document.Elements.Count ? document.Elements[index].Parent : null; e is not null; e = e.Parent)
        {
            if (!e.IsPropertyElement && Model.ItemFor(e).ItemType is { } type && Matches(type) && ++found == level)
            {
                return type;
            }
        }

        return null;
    }

    private static DependencyObject? Up(DependencyObject d) => VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);

    /// <summary>An event's handler parameters: the delegate's Invoke parameters as "FullTypeName name".</summary>
    public HostResponse EventSignature(long id, int index, string name)
    {
        XamlModelItem item = Model.ItemAt(index);
        System.Reflection.EventInfo e = item.ItemType.GetEvent(name) ?? throw new ArgumentException($"{item.ItemType.Name} has no event '{name}'.");
        System.Reflection.ParameterInfo[] parameters = e.EventHandlerType!.GetMethod("Invoke")!.GetParameters();
        return new HostResponse
        {
            Id = id,
            Ok = true,
            Parameters = [.. parameters.Select(p => $"{(p.ParameterType == typeof(object) ? "object" : TypeName(p.ParameterType))} {p.Name}")],
        };
    }

    /// <summary>
    /// Where and how an element's text is edited in place (F2; Phase 16l): the property that holds it (a
    /// TextBlock's Text, a headered control's Header, a ContentControl's Content), its text, and the bounds and font of
    /// the TextBlock that shows it (the element's own when none shows it). Content that is not plain text (an element,
    /// inlines, a markup extension, a property element, a value from elsewhere) is refused with a message.
    /// </summary>
    public HostResponse TextEdit(long id, int index)
    {
        XamlModelItem item = Model.ItemAt(index);
        XamlElement element = Model.Document.Elements[index];
        object? instance = item.GetCurrentValue();
        string type = element.LocalName;
        string property = instance switch
        {
            TextBlock => "Text",
            HeaderedContentControl => "Header",
            ContentControl => "Content",
            _ => throw new ArgumentException($"{type} has no text to edit on the surface."),
        };

        string NotText(string what) => $"{type}'s {property} is {what}, not plain text: edit it in the Properties window or the XAML.";
        if (element.Elements.Any(e => e.IsPropertyElement && e.LocalName.EndsWith("." + property, StringComparison.Ordinal)))
        {
            throw new ArgumentException(NotText("a property element"));
        }

        string? text = null;
        if (element.Attribute(property) is { } attribute)
        {
            if (attribute.Value.StartsWith('{') && !attribute.Value.StartsWith("{}", StringComparison.Ordinal))
            {
                throw new ArgumentException(NotText("a markup extension"));
            }

            text = attribute.Value.StartsWith("{}", StringComparison.Ordinal) ? attribute.Value[2..] : attribute.Value;
        }

        // Text and Content are the content properties: written as the element's content, plain text only.
        if (property != "Header")
        {
            if (element.Elements.FirstOrDefault(e => !e.IsPropertyElement) is { } child)
            {
                throw new ArgumentException(NotText($"a {child.LocalName}"));
            }

            if (element.Children.OfType<XamlMarkup>().Any())
            {
                throw new ArgumentException(NotText("markup"));
            }

            string written = string.Concat(element.Children.OfType<XamlText>().Select(t => t.Value)).Trim();
            if (written.Length > 0)
            {
                text = written; // XamlText.Value is decoded already
            }
        }

        object? value = instance switch
        {
            TextBlock t => t.Text,
            HeaderedContentControl h => h.Header,
            ContentControl c => c.Content,
            _ => null,
        };
        if (text is null && value is not null and not string)
        {
            throw new ArgumentException(NotText($"a {value.GetType().Name}"));
        }

        text ??= value as string ?? string.Empty;
        if (text.Contains('\n', StringComparison.Ordinal) || text.Contains('\r', StringComparison.Ordinal))
        {
            // The box is one line: a line break would be lost.
            throw new ArgumentException($"{type}'s {property} has several lines: edit it in the Properties window or the XAML.");
        }

        var owner = (FrameworkElement)instance!;
        // The TextBlock that shows the text (a ContentPresenter makes one for a string), else the element itself.
        TextBlock? shown = owner as TextBlock ?? (text.Length == 0 ? null : Descendants(owner).OfType<TextBlock>().FirstOrDefault(t => t.Text == text));
        Control? font = owner as Control;
        Rect bounds = BoundsOf(shown ?? owner);
        return new HostResponse
        {
            Id = id,
            Ok = true,
            TextEdit = new HostTextEdit(
                property,
                text,
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height,
                (shown?.FontFamily ?? font?.FontFamily)?.Source ?? "Segoe UI",
                shown?.FontSize ?? font?.FontSize ?? 12,
                (shown?.FontWeight ?? font?.FontWeight ?? FontWeights.Normal).ToOpenTypeWeight(),
                (shown?.FontStyle ?? font?.FontStyle) == FontStyles.Italic),
        };

        static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (DependencyObject d in Descendants(child))
                {
                    yield return d;
                }
            }
        }
    }

    // A type's full name with generic arguments in angle brackets (System.Windows.RoutedPropertyChangedEventArgs<System.Double>),
    // which the code-behind writes in its language; FullName would give the CLR's backtick form.
    private static string TypeName(Type type)
    {
        if (!type.IsGenericType)
        {
            return type.FullName ?? type.Name;
        }

        string name = type.GetGenericTypeDefinition().FullName ?? type.Name;
        return $"{name[..name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(",", type.GetGenericArguments().Select(TypeName))}>";
    }

    private static int Run(Action action)
    {
        action();
        return 0;
    }

    // A command and property values for the elements it selected (the new one, the moved ones), in one undo step.
    private CommandResult WithValues(string description, HostEdit edit, Func<CommandResult> command, Func<CommandResult, IReadOnlyList<int>> targets)
    {
        if (edit.Values.Length == 0)
        {
            return command();
        }

        ModelCommit? commit = null;
        void OnCommit(ModelCommit c) => commit = c;
        Model.Committed += OnCommit;
        IReadOnlyList<int> selection;
        try
        {
            using ModelEditingScope scope = Model.BeginEdit(description);
            CommandResult inner = command();
            selection = targets(inner);
            XamlModelItem[] items = [.. selection.Select(Model.ItemAt)];
            foreach (HostPropertyValue v in edit.Values)
            {
                PropertyGrid.Set(items, Features, v.Name, v.Text);
            }

            scope.Complete();
        }
        finally
        {
            Model.Committed -= OnCommit;
        }

        return new CommandResult(commit, [.. selection]);
    }

    private CommandResult InScope(string description, XamlModelItem[] items, Action<XamlModelItem[]> change)
    {
        ModelCommit? commit = null;
        void OnCommit(ModelCommit c) => commit = c;
        Model.Committed += OnCommit;
        try
        {
            using ModelEditingScope scope = Model.BeginEdit(description);
            change(items);
            scope.Complete();
        }
        finally
        {
            Model.Committed -= OnCommit;
        }

        return new CommandResult(commit, [.. items.Where(i => i.IsAttached).Select(i => i.Element.Index)]);
    }

    // ------------------------------------------------------------ smart tags

    /// <summary>Whether an element has smart-tag actions.</summary>
    public bool HasActions(int index) =>
        index >= 0 && index < Model.Document.Elements.Count && Features.Get<ActionProvider>(Model.ItemAt(index).ItemType).Count > 0;

    /// <summary>
    /// The snap lines an element's <see cref="SnapLineProvider"/>s declare, most specific first, or null for none. Only
    /// the first baseline counts. A provider that throws is reported and its lines left out.
    /// </summary>
    public HostSnapLine[]? SnapLines(int index)
    {
        if (index < 0 || index >= Model.Document.Elements.Count)
        {
            return null;
        }

        ModelItem item = Model.ItemAt(index);
        IReadOnlyList<SnapLineProvider> providers = Features.Get<SnapLineProvider>(item.ItemType);
        if (providers.Count == 0)
        {
            return null;
        }

        var lines = new List<HostSnapLine>();
        bool baseline = false;
        foreach (SnapLineProvider provider in providers)
        {
            try
            {
                foreach (SnapLine line in provider.GetSnapLines(item)?.ToArray() ?? [])
                {
                    if (line is null || (line.Type == SnapLineType.Baseline && baseline))
                    {
                        continue;
                    }

                    baseline |= line.Type == SnapLineType.Baseline;
                    lines.Add(new HostSnapLine { Type = line.Type.ToString().ToLowerInvariant(), Offset = line.Offset });
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Features.ReportFailure(provider.GetType(), e);
            }
        }

        return lines.Count == 0 ? null : [.. lines];
    }

    /// <summary>The smart-tag entries of an element: every action provider's, most specific first.</summary>
    public HostResponse Actions(long id, int index)
    {
        var failures = new List<FeatureFailure>();
        Features.Failed += failures.Add;
        try
        {
            var actions = new List<HostAction>();
            foreach ((DesignerAction action, string actionId) in ActionsOf(Model.ItemAt(index)))
            {
                string kind = action switch
                {
                    DesignerActionMethod => "method",
                    DesignerActionProperty => "property",
                    DesignerActionHeader => "header",
                    _ => "text",
                };
                actions.Add(new HostAction(actionId, kind, action.DisplayName, action.Category, action.Description));
            }

            return new HostResponse { Id = id, Ok = true, Actions = [.. actions], Failures = Failures(failures) };
        }
        finally
        {
            Features.Failed -= failures.Add;
        }
    }

    private List<(DesignerAction Action, string Id)> ActionsOf(XamlModelItem item)
    {
        var result = new List<(DesignerAction, string)>();
        IReadOnlyList<ActionProvider> providers = Features.Get<ActionProvider>(item.ItemType);
        for (int p = 0; p < providers.Count; p++)
        {
            ActionProvider provider = providers[p];
            try
            {
                int a = 0;
                foreach (DesignerAction action in provider.GetActions(item).ToArray())
                {
                    result.Add((action, $"{p}:{a++}"));
                }
            }
            catch (Exception e)
            {
                Features.ReportFailure(provider.GetType(), e);
            }
        }

        return result;
    }

    private CommandResult Invoke(int index, string actionId)
    {
        XamlModelItem target = Model.ItemAt(index);
        Dictionary<(int Index, string Kind), string> before = WpfNT.Designer.Server.SurfaceHost.ViewState.Snapshot(LiveOf([target]));
        CommandResult result = InvokeAction(index, actionId);
        if (result.Commit is null)
        {
            // A smart-tag command that changed no source may have changed a design-time view state of its element.
            RecordViewState(before, [target]);
        }

        return result;
    }

    private CommandResult InvokeAction(int index, string actionId)
    {
        XamlModelItem item = Model.ItemAt(index);
        (DesignerAction action, _) = ActionsOf(item).FirstOrDefault(a => a.Id == actionId);
        if (action is not DesignerActionMethod method)
        {
            throw new ArgumentException($"'{actionId}' is not a command of {item.ItemType.Name}.", nameof(actionId));
        }

        ModelCommit? commit = null;
        void OnCommit(ModelCommit c) => commit = c;
        Model.Committed += OnCommit;
        try
        {
            using ModelEditingScope scope = Model.BeginEdit(method.DisplayName);
            try
            {
                method.Invoke(item);
            }
            catch (Exception e)
            {
                // Extension code: reverted and reported; the session goes on.
                Features.ReportFailure(method.Invoke.Method.DeclaringType ?? typeof(DesignerActionMethod), e);
                return new CommandResult(null, [index]);
            }

            scope.Complete();
        }
        finally
        {
            Model.Committed -= OnCommit;
        }

        return new CommandResult(commit, item.IsAttached ? [item.Element.Index] : []);
    }

    // ------------------------------------------------------------ context menu entries (Phase 16r)

    /// <summary>
    /// The context menu entries of the selection's <see cref="ContextMenuProvider"/>s (those of the primary selection's
    /// type, most specific first), flattened in menu order with their submenu's id.
    /// </summary>
    public HostResponse MenuItems(long id, int[] indexes)
    {
        var failures = new List<FeatureFailure>();
        Features.Failed += failures.Add;
        try
        {
            HostMenuItem[] items = [.. MenuOf(indexes).Select(m => new HostMenuItem(m.Id, m.Parent, m.Action.Title, m.Enabled, m.Action.Checked, m.Action.DesignerCommand, m.BuiltIn))];
            return new HostResponse { Id = id, Ok = true, MenuItems = items, Failures = Failures(failures) };
        }
        finally
        {
            Features.Failed -= failures.Add;
        }
    }

    private List<(MenuAction Action, string Id, string? Parent, bool Enabled, bool BuiltIn)> MenuOf(int[] indexes)
    {
        var result = new List<(MenuAction, string, string?, bool, bool)>();
        XamlModelItem[] selection = [.. indexes.Where(i => i >= 0 && i < Model.Document.Elements.Count).Select(Model.ItemAt)];
        if (selection.Length == 0)
        {
            return result;
        }

        IReadOnlyList<ContextMenuProvider> providers = Features.Get<ContextMenuProvider>(selection[0].ItemType);
        for (int p = 0; p < providers.Count; p++)
        {
            ContextMenuProvider provider = providers[p];
            bool builtIn = provider.GetType().Assembly == typeof(WpfNT.Designer.Design.BuiltInMetadata).Assembly;
            var entries = new List<(MenuAction, string, string?, bool, bool)>();
            try
            {
                int a = 0;
                foreach (MenuAction action in provider.GetItems(selection).ToArray())
                {
                    Add(entries, action, $"{p}:{a++}", null, true, builtIn);
                }
            }
            catch (Exception e)
            {
                // A provider that fails adds nothing (not half its entries).
                Features.ReportFailure(provider.GetType(), e);
                continue;
            }

            result.AddRange(entries);
        }

        return result;

        static void Add(List<(MenuAction, string, string?, bool, bool)> list, MenuAction action, string id, string? parent, bool parentEnabled, bool builtIn)
        {
            bool enabled = parentEnabled && action.Enabled;
            list.Add((action, id, parent, action.Enabled, builtIn));
            int c = 0;
            foreach (MenuAction child in action.Children.ToArray())
            {
                Add(list, child, $"{id}/{c++}", id, enabled, builtIn);
            }
        }
    }

    // Runs an entry's Execute on the selection in one editing scope (one undo step); what it changed is reverted and
    // reported when it throws, as for a smart-tag command.
    private CommandResult RunMenuItem(int[] indexes, string itemId)
    {
        (MenuAction action, _, _, _, _) = MenuOf(indexes).FirstOrDefault(m => m.Id == itemId);
        if (action is null)
        {
            throw new ArgumentException($"'{itemId}' is not a context menu entry of the selection.", nameof(itemId));
        }

        if (!IsEnabled(itemId) || action.Children.Count > 0 || action.DesignerCommand is not null)
        {
            throw new ArgumentException($"'{action.Title}' cannot be run.", nameof(itemId));
        }

        XamlModelItem[] items = [.. indexes.Select(Model.ItemAt)];
        ModelCommit? commit = null;
        void OnCommit(ModelCommit c) => commit = c;
        Model.Committed += OnCommit;
        try
        {
            using ModelEditingScope scope = Model.BeginEdit(action.Title);
            try
            {
                action.Execute([.. items]);
            }
            catch (Exception e)
            {
                Features.ReportFailure(action.GetType() == typeof(MenuAction) ? typeof(ContextMenuProvider) : action.GetType(), e);
                return new CommandResult(null, indexes);
            }

            scope.Complete();
        }
        finally
        {
            Model.Committed -= OnCommit;
        }

        return new CommandResult(commit, [.. items.Where(i => i.IsAttached).Select(i => i.Element.Index)]);

        // An entry inside a disabled submenu is disabled too.
        bool IsEnabled(string id)
        {
            var all = MenuOf(indexes);
            for (string? at = id; at is not null;)
            {
                var entry = all.First(m => m.Id == at);
                if (!entry.Enabled)
                {
                    return false;
                }

                at = entry.Parent;
            }

            return true;
        }
    }

    /// <summary>
    /// Scrolls the content of a ScrollViewer on the surface (Phase 16e, <c>view/scroll</c>): design-time view state, kept
    /// in the view-state map and never written to the source. Returns whether the content moved.
    /// </summary>
    public bool Scroll(int index, double deltaX, double deltaY)
    {
        if (index < 0 || index >= Model.Document.Elements.Count || !double.IsFinite(deltaX) || !double.IsFinite(deltaY)
            || Model.ItemAt(index) is not { } item || item.GetCurrentValue() is not ScrollViewer viewer)
        {
            throw new ArgumentException($"e{index} is not a ScrollViewer on the surface.", nameof(index));
        }

        Dictionary<(int Index, string Kind), string> before = WpfNT.Designer.Server.SurfaceHost.ViewState.Snapshot(LiveOf([item]));
        string old = SurfaceHost.ViewStateKind.FormatOffset(viewer);
        viewer.ScrollToHorizontalOffset(Math.Max(0, viewer.HorizontalOffset + deltaX));
        viewer.ScrollToVerticalOffset(Math.Max(0, viewer.VerticalOffset + deltaY));
        RecordViewState(before, [item]);
        return SurfaceHost.ViewStateKind.FormatOffset(viewer) != old;
    }

    // ------------------------------------------------------------ adorners

    /// <summary>
    /// Activates the adorner providers of the primary selection (deactivating the previous ones) and renders their
    /// adorners into a transparent bitmap of the viewport, or returns null when there are none.
    /// </summary>
    public PixelBuffer? Adorners(int index, RenderViewport viewport) => Adorners(index, viewport, true, out _);

    /// <summary>
    /// Runs the selection behaviors of the primary selection and its ancestors (design-time views such as the shown
    /// tab) when <paramref name="selectionChanged"/> (Phase 16e: a refresh with the same selection keeps the view), then
    /// renders the adorners; <paramref name="viewChanged"/> tells whether a behavior changed the live view.
    /// </summary>
    /// <param name="index">The primary selection, or -1.</param>
    /// <param name="viewport">The viewport.</param>
    /// <param name="selectionChanged">Whether the primary selection changed (runs the selection behaviors; Phase 16e).</param>
    /// <param name="viewChanged">Whether a behavior changed the live view.</param>
    /// <param name="selection">The whole selection, primary first (published as the Selection context item; Phase 16r); null: the primary alone.</param>
    public PixelBuffer? Adorners(int index, RenderViewport viewport, bool selectionChanged, out bool viewChanged, IReadOnlyList<int>? selection = null)
    {
        SetSelection(selection ?? (index >= 0 ? [index] : []));
        ShowViewport(viewport);
        // The menus of the selection open, the others close (Phase 16q), on every refresh: they follow the selection
        // even when it did not change (Phase 16e's selectionChanged only gates the selection behaviors).
        viewChanged = TemplateScope is null && menus.ShowFor(index, live);
        if (selectionChanged && index >= 0 && index < Model.Document.Elements.Count)
        {
            XamlModelItem selected = Model.ItemAt(index);
            var chain = new List<ModelItem>();
            for (ModelItem? owner = selected; owner is not null; owner = owner.Parent)
            {
                chain.Add(owner);
            }

            Dictionary<(int Index, string Kind), string> before = WpfNT.Designer.Server.SurfaceHost.ViewState.Snapshot(LiveOf(chain));
            var changedOwners = new List<ModelItem>();
            foreach (ModelItem owner in chain)
            {
                foreach (SelectionBehavior behavior in Features.Get<SelectionBehavior>(owner.ItemType))
                {
                    try
                    {
                        if (behavior.OnSelectionWithin(owner, selected))
                        {
                            viewChanged = true;
                            changedOwners.Add(owner);
                        }
                    }
                    catch (Exception e)
                    {
                        Features.ReportFailure(behavior.GetType(), e);
                    }
                }
            }

            if (viewChanged)
            {
                RecordViewState(before, changedOwners);
            }
        }

        foreach (AdornerProvider provider in active)
        {
            try
            {
                provider.Deactivate();
            }
            catch (Exception e)
            {
                Features.ReportFailure(provider.GetType(), e);
            }
        }

        active.Clear();
        if (index < 0 || index >= Model.Document.Elements.Count || Model.ItemAt(index) is not { View: { } view } item)
        {
            return null;
        }

        var layer = new Canvas();
        foreach (AdornerProvider provider in Features.Get<AdornerProvider>(item.ItemType))
        {
            try
            {
                provider.Activate(item);
                active.Add(provider);
                foreach (UIElement adorner in provider.Adorners.ToArray())
                {
                    Place(layer, adorner, view.Bounds, AdornerPanel.GetPlacement(adorner));
                }
            }
            catch (Exception e)
            {
                Features.ReportFailure(provider.GetType(), e);
            }
        }

        if (layer.Children.Count == 0)
        {
            return null;
        }

        return new SurfaceRenderer(layer).Render(viewport);
    }

    private static void Place(Canvas layer, UIElement adorner, Rect bounds, AdornerPlacement placement)
    {
        if (adorner is FrameworkElement { Parent: Panel old })
        {
            old.Children.Remove(adorner);
        }

        adorner.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = placement.Horizontal == AdornerAnchor.Stretch ? bounds.Width : placement.Size?.Width ?? adorner.DesiredSize.Width;
        double height = placement.Vertical == AdornerAnchor.Stretch ? bounds.Height : placement.Size?.Height ?? adorner.DesiredSize.Height;
        static double At(AdornerAnchor anchor, double start, double length, double size) => anchor switch
        {
            AdornerAnchor.End => start + length - size,
            AdornerAnchor.Before => start - size,
            AdornerAnchor.After => start + length,
            AdornerAnchor.Center => start + ((length - size) / 2),
            _ => start,
        };
        Canvas.SetLeft(adorner, At(placement.Horizontal, bounds.X, bounds.Width, width) + placement.Offset.X);
        Canvas.SetTop(adorner, At(placement.Vertical, bounds.Y, bounds.Height, height) + placement.Offset.Y);
        if (adorner is FrameworkElement fe)
        {
            fe.Width = width;
            fe.Height = height;
        }

        layer.Children.Add(adorner);
    }

    // ------------------------------------------------------------ property editors

    /// <summary>The prefix of an editor name that opens a property's extended editor (Phase 16d): <c>@extended:Shape</c>.</summary>
    public const string ExtendedEditorPrefix = "@extended:";

    /// <summary>The prefix of an editor name that opens a category editor by id (Phase 16d): <c>@category:Namespace.Type</c>.</summary>
    public const string CategoryEditorPrefix = "@category:";

    /// <summary>
    /// Creates the editor of a property: the <see cref="PropertyValueEditorAttribute"/> on the property, else on the
    /// property's type (a dialog editor's content, else the inline editor). With <see cref="ExtendedEditorPrefix"/> it is
    /// the extended part of an <see cref="ExtendedPropertyValueEditor"/>; with <see cref="CategoryEditorPrefix"/> a
    /// category editor of the element (Phase 16d). Returns null when there is none.
    /// </summary>
    public FrameworkElement? CreateEditor(int index, string property, ItemTypeCatalog? catalog = null) =>
        CreateEditor(index, property, catalog, out _);

    /// <summary>Creates the editor of a property, as the other overload, and names the editor's type (its provider).</summary>
    public FrameworkElement? CreateEditor(int index, string property, ItemTypeCatalog? catalog, out Type? provider)
    {
        provider = null;
        XamlModelItem item = Model.ItemAt(index);
        if (catalog is not null)
        {
            // What "Add another item" offers (Phase 16e): published for the editor, as Visual Studio's Select Object.
            Context.Services.Publish(catalog);
        }

        if (property.StartsWith(CategoryEditorPrefix, StringComparison.Ordinal))
        {
            return PropertyGrid.CreateCategoryEditor(item, Features, property[CategoryEditorPrefix.Length..], out provider);
        }

        bool extended = property.StartsWith(ExtendedEditorPrefix, StringComparison.Ordinal);
        if (extended)
        {
            property = property[ExtendedEditorPrefix.Length..];
        }

        Type? editorType = PropertyGrid.EditorType(item, Features, property, item.ItemType.GetProperty(property)?.PropertyType);
        if (editorType is null || (extended && !typeof(ExtendedPropertyValueEditor).IsAssignableFrom(editorType)))
        {
            return null;
        }

        provider = editorType;
        try
        {
            var editor = (PropertyValueEditor)Activator.CreateInstance(editorType)!;
            var value = new PropertyValue(item.Properties[property]);
            return editor switch
            {
                ExtendedPropertyValueEditor x when extended => x.CreateExtendedEditor(value),
                DialogPropertyValueEditor dialog => dialog.CreateDialogContent(value),
                _ => editor.CreateInlineEditor(value),
            };
        }
        catch (Exception e)
        {
            Features.ReportFailure(editorType, e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e);
            return null;
        }
    }

    /// <summary>The template properties Edit Additional Templates offers for an element (Phase 16q), or null.</summary>
    public string[]? AdditionalTemplates(int index)
    {
        if (index < 0 || index >= Model.Document.Elements.Count)
        {
            return null;
        }

        try
        {
            string[] properties = DesignCommands.AdditionalTemplates(Model.ItemAt(index).ItemType);
            return properties.Length == 0 ? null : properties;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>The event a double-click on an element creates a handler for (Phase 16l), or null.</summary>
    public string? DefaultEvent(int index)
    {
        if (index < 0 || index >= Model.Document.Elements.Count)
        {
            return null;
        }

        try
        {
            return DesignCommands.DefaultEvent(Model.ItemAt(index).ItemType, isRoot: Model.Document.Elements[index].Parent is null);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Whether an element is a container, can take a new child, and places children freely.</summary>
    public (bool Container, bool Accepts, bool FreeForm) ContainerInfo(int index)
    {
        if (index < 0 || index >= Model.Document.Elements.Count)
        {
            return default;
        }

        XamlModelItem item = Model.ItemAt(index);
        bool container = Commands.IsContainer(item);
        if (!container)
        {
            return default;
        }

        bool accepts = Commands.CanParent(item, typeof(UIElement));
        // An inline host (a TextBlock; Phase 16r) takes inlines only: not a container for controls.
        return !accepts && Commands.CanParent(item, typeof(System.Windows.Documents.Inline)) ? default : (true, accepts, Commands.IsFreeForm(item));
    }

    /// <summary>Whether an element takes inlines (a TextBlock, Paragraph or Span; Phase 16r): a Hyperlink can be dropped into it.</summary>
    public bool AcceptsInlines(int index) =>
        index >= 0 && index < Model.Document.Elements.Count && Commands.CanParent(Model.ItemAt(index), typeof(System.Windows.Documents.Hyperlink));

    /// <summary>
    /// The problems of failed designer extensions: a short message naming the extension, and the exception's frames
    /// (the problems banner shows them as a call stack that opens on request). The designer's and the framework's frames
    /// carry no source paths, which would be the designer's build machine's; the extension's own frames keep theirs.
    /// </summary>
    public static HostDiagnostic[]? Failures(IReadOnlyCollection<FeatureFailure> failures) => failures.Count == 0 ? null :
        [.. failures.Select(f => new HostDiagnostic
        {
            Message = $"Designer extension {f.Provider} failed{(f.Disabled ? " and is disabled for this session" : string.Empty)}: {f.Message}",
            Code = "designer-extension",
            Exception = f.Exception is { } thrown ? new WpfNT.Designer.Protocol.Messages.DiagnosticException
            {
                Type = thrown.Type,
                Message = thrown.Message,
                Frames = [.. thrown.Frames.Select(frame => frame.User
                    ? new WpfNT.Designer.Protocol.Messages.DiagnosticFrame { Method = frame.Method, User = true, Path = frame.Path, Line = frame.Line, Column = frame.Column }
                    : new WpfNT.Designer.Protocol.Messages.DiagnosticFrame { Method = frame.Method, User = false })],
            } : null,
        })];

    private static string FriendlyName(Type t) => t.IsGenericType ? $"{t.Name[..t.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", t.GetGenericArguments().Select(FriendlyName))}>" : t.Name;

    // A control bound to a data member, dropped into a parent; the path is rebased onto the parent's data context.
    private CommandResult AddBound(HostEdit edit)
    {
        int parentIndex = edit.Target ?? throw new ArgumentException("The edit names no parent.");
        int listedFor = edit.Indexes.Length > 0 ? edit.Indexes[0] : parentIndex;
        DataContextInfo listed = DataBindings.ContextOf(Model.ItemAt(listedFor), this.path);
        DataContextInfo target = DataBindings.ContextOf(Model.ItemAt(parentIndex), this.path);
        string memberPath = DataBindings.Rebase(listed, edit.Name ?? string.Empty, target);
        Type? contextType = listed.Top == target.Top ? target.Type : listed.Type;
        string? sourceKey = null;
        if (listed.Top != target.Top && target.Type is not null)
        {
            // The target's context comes from elsewhere (an item template, a resource; Phase 16q): the path from its own
            // context, else the listed resource as the binding's Source; else the member cannot be bound there.
            (contextType, memberPath, sourceKey) = DataBindings.RebaseOutside(Model.ItemAt(listedFor), edit.Name ?? string.Empty, Model.ItemAt(parentIndex), this.path)
                ?? throw new InvalidOperationException(
                    $"'{edit.Name}' of {listed.Type?.Name ?? "the listed data context"} cannot be bound here: this element's data context ({target.Type.Name}) does not start from that context, "
                    + "and that context is not a resource the binding could name as its Source. Drop it where that context applies, or list the members of this element's context.");
        }

        if (contextType is null)
        {
            throw new InvalidOperationException("The element has no design-time data context; set one in the Data panel first.");
        }

        if (DataBindings.BoundMarkup(contextType, memberPath, XamlEditor.IndentUnit(Model.Document), sourceKey) is not { } bound)
        {
            throw new InvalidOperationException($"{contextType.Name} has no member '{memberPath}'.");
        }

        HostPlacement? box = edit.Items.Length > 0 ? edit.Items[0] : null;
        return Commands.AddMarkup(bound.Description, bound.Markup, parentIndex, box is null ? default : new Rect(box.X, box.Y, box.Width, box.Height), bound.Size);
    }

    private static Placement[] Placements(HostEdit edit) => [.. edit.Items.Select(p => new Placement(p.Index, new Rect(p.X, p.Y, p.Width, p.Height)))];

    // A toolbox drop (HostEditKind.Add).
    private CommandResult AddSized(HostEdit edit)
    {
        Type type = ResolveType(edit.TypeNamespace, edit.TypeName);
        Rect box = edit.Items.Length > 0 ? new Rect(edit.Items[0].X, edit.Items[0].Y, edit.Items[0].Width, edit.Items[0].Height) : default;
        var defaultSize = new Size(edit.DefaultWidth, edit.DefaultHeight);
        AddSizing sizing = edit.Sizing is { } named ? Enum.Parse<AddSizing>(named, ignoreCase: true) : AddSizing.Sized;
        int parent = edit.Target ?? 0;
        if (sizing == AddSizing.Auto && !edit.NoPlacement && box.Width <= 0 && box.Height <= 0 && NaturalDropSize(type, parent, box) is { } size)
        {
            (sizing, defaultSize) = (AddSizing.Sized, size);
        }

        return Commands.Add(type, parent, box, defaultSize, edit.Position, !edit.NoPlacement, sizing);
    }

    // P9: a WPF NT control dropped at its natural size that has hardly any (under 12 px: a closed InfoBar, an empty SplitView or
    // ChipGroup) or one larger than the room its parent has from the drop point (a GanttView in a small window) gets a
    // size: a 100 px length for one it lacks, the room left for one too long. Null when its natural size fits. Only WPF
    // NT's own controls are measured (WPF's drop as Visual Studio drops them): measuring creates one, and a project's
    // code runs only in the document (Disable project code).
    private Size? NaturalDropSize(Type type, int parentIndex, Rect box)
    {
        if (!(type.Assembly.GetName().Name ?? string.Empty).StartsWith("WpfNt.", StringComparison.Ordinal))
        {
            return null;
        }

        // Measured in the parent, where its styles and inherited values (font, theme) reach it, then taken out.
        if (!LiveOf([Model.ItemAt(parentIndex)]).TryGetValue(((XamlModelItem)Model.ItemAt(parentIndex)).LoadIndex, out FrameworkElement? parent)
            || parent is not System.Windows.Controls.Panel panel)
        {
            return null;
        }

        Size natural;
        UIElement? probe = null;
        try
        {
            probe = Activator.CreateInstance(type) as UIElement;
            if (probe is null)
            {
                return null;
            }

            panel.Children.Add(probe);
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            natural = probe.DesiredSize;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            if (probe is not null)
            {
                panel.Children.Remove(probe);
            }
        }

        const double Small = 12;
        const double Box = 100;
        Rect room = BoundsOf(parent);
        double roomWidth = room.IsEmpty ? double.PositiveInfinity : Math.Max(Box, room.Right - box.X);
        double roomHeight = room.IsEmpty ? double.PositiveInfinity : Math.Max(Box, room.Bottom - box.Y);
        if (natural.Width >= Small && natural.Height >= Small && natural.Width <= roomWidth && natural.Height <= roomHeight)
        {
            return null;
        }

        double width = natural.Width < Small ? Box : Math.Min(Math.Ceiling(natural.Width), Math.Floor(roomWidth));
        double height = natural.Height < Small ? Box : Math.Min(Math.Ceiling(natural.Height), Math.Floor(roomHeight));
        return new Size(width, height);
    }

    private static Type ResolveType(string? ns, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("The edit names no element type.", nameof(name));
        }

        System.Xaml.XamlType? type = XamlReader.GetWpfSchemaContext().GetXamlType(new System.Xaml.Schema.XamlTypeName(ns ?? "http://schemas.microsoft.com/winfx/2006/xaml/presentation", name));
        return type?.UnderlyingType ?? throw new ArgumentException($"Unknown element type '{name}'.", nameof(name));
    }

    /// <summary>The live view of an element, measured when asked (design units relative to the root).</summary>
    private sealed class LiveView(FrameworkElement element, HostDesign design) : ViewItem
    {
        public override object PlatformObject => element;

        public override Rect Bounds => design.BoundsOf(element);

        public override Thickness Margin => element.Margin;

        public override Rect ContentBounds => LayoutCapture.ContentBounds(element, Bounds);

        public override double? Baseline => LayoutCapture.Baseline(element);
    }
}
