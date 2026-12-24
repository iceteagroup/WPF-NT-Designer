// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Xaml;
using System.Xaml.Schema;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>A finished editing scope: the document text before and after, as one undo step.</summary>
/// <param name="Description">The scope's description.</param>
/// <param name="Before">The text before the scope.</param>
/// <param name="After">The text after the scope.</param>
public sealed record ModelCommit(string Description, string Before, string After);

/// <summary>
/// The model of one XAML document: model items over the lossless <see cref="XamlDocument"/>. Every change is a
/// minimal text edit (<see cref="XamlEditor"/>); changes outside an editing scope get a scope of their own.
/// </summary>
public sealed class XamlModelService : ModelService
{
    internal const string Marker = "__designer_model";
    internal const string WpfNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    private readonly List<XamlModelItem> tracked = [];
    private readonly Stack<ScopeState> scopes = new();
    private readonly XamlSchemaContext schema;
    private readonly Func<XamlModelItem, ViewItem?> views;
    private readonly Action<ModelItem>? initializeDefaults;

    /// <summary>Initializes a new instance of the <see cref="XamlModelService"/> class.</summary>
    /// <param name="document">The document.</param>
    /// <param name="context">The editing context; the service publishes itself there.</param>
    /// <param name="views">The live views of items (by their element at load time), or null for none.</param>
    /// <param name="initializeDefaults">Runs default initializers for <see cref="CreateOptions.InitializeDefaults"/>.</param>
    /// <param name="schema">The XAML schema used to resolve element types; WPF's by default.</param>
    public XamlModelService(
        XamlDocument document,
        EditingContext context,
        Func<XamlModelItem, ViewItem?>? views = null,
        Action<ModelItem>? initializeDefaults = null,
        XamlSchemaContext? schema = null,
        System.Reflection.Assembly? localAssembly = null)
    {
        this.localAssembly = localAssembly;
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(context);
        Document = document;
        Context = context;
        this.views = views ?? (_ => null);
        this.initializeDefaults = initializeDefaults;
        this.schema = schema ?? System.Windows.Markup.XamlReader.GetWpfSchemaContext();
        context.Services.Publish<ModelService>(this);
        context.Services.Publish(this);

        // Items for the loaded elements, so each keeps the index its live view was loaded with; elements
        // inserted later have no view until the next load.
        foreach (XamlElement element in document.Elements)
        {
            tracked.Add(new XamlModelItem(this, element, element.Index));
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether inserting a new element into a parent whose content is text (a
    /// <c>&lt;Button&gt;OK&lt;/Button&gt;</c>) replaces the text (Phase 16r): set by the designer only while it adds an element
    /// the user confirmed. Otherwise such an insert is refused; an inline host keeps its text as a Run either way.
    /// </summary>
    public bool ReplaceTextContent { get; set; }

    /// <summary>
    /// Gets or sets what finds the parent of an inherited element (visual inheritance): the load index of the nearest
    /// element around it that the document knows, or -1. Set by the designer, which has the live tree.
    /// </summary>
    public Func<int, int>? InheritedParents { get; set; }

    internal XamlModelItem? InheritedParentOf(XamlModelItem item) =>
        item.LoadIndex >= 0 && InheritedParents?.Invoke(item.LoadIndex) is int index and >= 0 ? tracked.FirstOrDefault(i => i.IsAttached && i.LoadIndex == index) : null;

    /// <summary>Raised when an outermost editing scope completes with changes.</summary>
    public event Action<ModelCommit>? Committed;

    /// <summary>Gets the current document.</summary>
    public XamlDocument Document { get; private set; }

    /// <summary>Gets the editing context.</summary>
    public EditingContext Context { get; }

    /// <inheritdoc/>
    public override ModelItem Root => ItemFor(Document.Root);

    /// <summary>Gets a value indicating whether an editing scope is open.</summary>
    public bool InScope => scopes.Count > 0;

    /// <inheritdoc/>
    public override ModelItem? FromName(string name) =>
        Document.Elements.Where(e => !e.IsPropertyElement).Select(ItemFor).FirstOrDefault(i => i.Name == name);

    /// <inheritdoc/>
    public override ModelItem CreateItem(Type itemType, CreateOptions options)
    {
        ArgumentNullException.ThrowIfNull(itemType);
        return new XamlModelItem(this, itemType, (options & CreateOptions.InitializeDefaults) != 0);
    }

    /// <summary>
    /// Publishes the designer's selection as the <see cref="Selection"/> context item (Phase 16r), when it differs from
    /// the current one. Indexes outside the document are skipped.
    /// </summary>
    /// <param name="indexes">The selected elements, the primary first.</param>
    /// <returns>Whether the item changed (subscribers were called).</returns>
    public bool SetSelection(IEnumerable<int> indexes)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        XamlModelItem[] items = [.. indexes.Where(i => i >= 0 && i < Document.Elements.Count).Select(ItemAt)];
        if (Context.Items.GetValue<Selection>().SelectedObjects.SequenceEqual(items))
        {
            return false;
        }

        Context.Items.SetValue(new Selection(items));
        return true;
    }

    /// <summary>Publishes the active tool as the <see cref="Tool"/> context item (Phase 16r), when it changed.</summary>
    /// <param name="toolboxItemId">The toolbox item being created, or null for the selection tool (the pointer).</param>
    /// <returns>Whether the item changed.</returns>
    public bool SetTool(string? toolboxItemId)
    {
        if (Context.Items.GetValue<Tool>().CreationToolboxItemId == toolboxItemId)
        {
            return false;
        }

        Context.Items.SetValue(new Tool { CreationToolboxItemId = toolboxItemId });
        return true;
    }

    /// <summary>Publishes what the designer shows as the <see cref="DesignView"/> context item (Phase 16r), when it changed.</summary>
    /// <param name="zoom">The zoom factor.</param>
    /// <param name="visibleArea">The visible area, design units from the root's top left corner (empty when unknown).</param>
    /// <param name="templateScope">The element whose template is edited, or null.</param>
    /// <param name="templateProperty">The template property of the scope (null for Template).</param>
    /// <returns>Whether the item changed.</returns>
    public bool SetView(double zoom, System.Windows.Rect visibleArea, int? templateScope, string? templateProperty)
    {
        XamlModelItem? scope = templateScope is int i && i >= 0 && i < Document.Elements.Count ? ItemAt(i) : null;
        DesignView current = Context.Items.GetValue<DesignView>();
        if (current.Zoom == zoom && current.VisibleArea == visibleArea && current.TemplateScope == scope && current.TemplateProperty == (scope is null ? null : templateProperty))
        {
            return false;
        }

        Context.Items.SetValue(new DesignView { Zoom = zoom, VisibleArea = visibleArea, TemplateScope = scope, TemplateProperty = scope is null ? null : templateProperty });
        return true;
    }

    /// <summary>Gets the item of an element of the current document (the same instance while it stays valid).</summary>
    /// <param name="element">The element.</param>
    /// <returns>The item.</returns>
    public XamlModelItem ItemFor(XamlElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        XamlModelItem? item = tracked.FirstOrDefault(i => i.Start == element.Span.Start);
        if (item is null)
        {
            item = new XamlModelItem(this, element, loadIndex: -1);
            tracked.Add(item);
        }

        return item;
    }

    /// <summary>Gets the item of the element with an index in the current document.</summary>
    /// <param name="index">The element index.</param>
    /// <returns>The item.</returns>
    public XamlModelItem ItemAt(int index) => ItemFor(Document.Elements[index]);

    /// <summary>Opens an editing scope.</summary>
    /// <param name="description">The undo description.</param>
    /// <returns>The scope.</returns>
    public ModelEditingScope BeginEdit(string description)
    {
        scopes.Push(new ScopeState(Document, tracked.Where(i => i.IsAttached).ToDictionary(i => i, i => i.Start)));
        return new Scope(this) { Description = description };
    }

    internal ViewItem? ViewOf(XamlModelItem item) => views(item);

    // The project's assembly, which a clr-namespace without an assembly names in the project's own XAML (Phase 16g; the
    // model's types too, so a local control has its properties and events, found with a VB project).
    private readonly System.Reflection.Assembly? localAssembly;

    private string Local(string ns) => XamlLoader.WithLocalAssembly(ns, localAssembly);

    internal Type ResolveType(XamlElement element)
    {
        string ns = Local(element.NamespaceUri ?? WpfNamespace);
        XamlType? type = schema.GetXamlType(new XamlTypeName(ns, element.LocalName));
        return type?.UnderlyingType ?? typeof(object);
    }

    /// <summary>Whether a type has a property or an event that XAML can set by a simple name (Phase 16e).</summary>
    internal bool HasMember(Type type, string name)
    {
        try
        {
            if (schema.GetXamlType(type)?.GetMember(name) is not null)
            {
                return true;
            }
        }
        catch (Exception e) when (e is XamlSchemaException or TypeLoadException or System.IO.FileNotFoundException)
        {
        }

        return type.GetMember(name, System.Reflection.MemberTypes.Property | System.Reflection.MemberTypes.Event, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Length > 0;
    }

    /// <summary>Resolves a type by XAML namespace and name (a <c>d:DesignInstance</c> type reference), or null.</summary>
    internal Type? ResolveTypeName(string ns, string name)
    {
        try
        {
            return schema.GetXamlType(new XamlTypeName(Local(ns), name))?.UnderlyingType;
        }
        catch (Exception e) when (e is System.IO.FileNotFoundException or System.IO.FileLoadException or BadImageFormatException or TypeLoadException or XamlSchemaException)
        {
            return null;
        }
    }

    /// <summary>Resolves the owner type of an attached property attribute (<c>prefix:Owner.Name</c>).</summary>
    internal Type? ResolveOwner(XamlElement element, string prefix, string owner)
    {
        string? ns = prefix.Length == 0
            ? Document.Root.Attribute("xmlns")?.Value ?? WpfNamespace
            : Document.Root.Attribute($"xmlns:{prefix}")?.Value;
        return ns is null ? null : schema.GetXamlType(new XamlTypeName(Local(ns), owner))?.UnderlyingType;
    }

    internal void RunInitializer(ModelItem item) => initializeDefaults?.Invoke(item);

    /// <summary>Applies edits in an implicit scope when no scope is open.</summary>
    internal void Change(string description, Action change)
    {
        if (InScope)
        {
            change();
            return;
        }

        using ModelEditingScope scope = BeginEdit(description);
        change();
        scope.Complete();
    }

    /// <summary>Applies edits to the document and moves every tracked item's offset.</summary>
    internal void Apply(IReadOnlyList<SourceEdit> edits)
    {
        if (edits.Count == 0)
        {
            return;
        }

        SourceEdit[] ordered = [.. edits.OrderBy(e => e.Start)];
        foreach (XamlModelItem item in tracked.Where(i => i.IsAttached).ToArray())
        {
            int start = item.Start;
            int delta = 0;
            bool removed = false;
            foreach (SourceEdit edit in ordered)
            {
                if (edit.End <= start && !(edit.Length > 0 && edit.Start == start))
                {
                    delta += edit.NewText.Length - edit.Length;
                }
                else if (edit.Start <= start && edit.End > start)
                {
                    removed = true;
                    break;
                }
            }

            if (removed)
            {
                item.Detach();
                tracked.Remove(item);
            }
            else
            {
                item.Start = start + delta;
            }
        }

        Document = Document.Apply(ordered);
    }

    /// <summary>Finds the element of an attached item in the current document.</summary>
    internal XamlElement ElementOf(XamlModelItem item) =>
        Document.Elements.FirstOrDefault(e => e.Span.Start == item.Start)
        ?? throw new InvalidOperationException($"The model item at offset {item.Start} is no longer in the document.");

    /// <summary>Re-attaches an item to the element that carries a marker value, and removes the marker.</summary>
    internal void Reattach(XamlModelItem item, string mark)
    {
        XamlElement element = Document.Elements.Single(e => e.Attribute(Marker)?.Value == mark);
        tracked.RemoveAll(i => i != item && i.Start == element.Span.Start);
        item.Start = element.Span.Start;
        if (!tracked.Contains(item))
        {
            tracked.Add(item);
        }

        Apply(XamlEditor.RemoveAttribute(Document, element, Marker));
    }

    /// <summary>Inserts raw markup (a pasted element) as a content child and returns its item.</summary>
    internal XamlModelItem InsertMarkup(XamlModelItem parent, int index, string markup)
    {
        string mark = $"p{Guid.NewGuid():N}";
        int end = markup.TrimEnd().EndsWith("/>", StringComparison.Ordinal) ? markup.TrimEnd().Length - 2 : markup.IndexOf('>', StringComparison.Ordinal);
        string marked = markup.Insert(end, $" {Marker}=\"{mark}\"");
        Apply(XamlEditor.InsertElement(Document, parent.Element, index, marked));
        var item = new XamlModelItem(this, Document.Elements.Single(e => e.Attribute(Marker)?.Value == mark), loadIndex: -1);
        tracked.Add(item);
        Reattach(item, mark);
        return item;
    }

    /// <summary>
    /// Adds a resource (element markup with its x:Key) at the end of an element's resources, the root's by default
    /// (Phase 15b; Visual Studio's "Define in: This document" and its element): into <c>&lt;Element.Resources&gt;</c>,
    /// created when missing, or into the explicit ResourceDictionary it holds.
    /// </summary>
    internal XamlModelItem InsertResource(string markup, XamlModelItem? owner = null)
    {
        XamlElement Owner() => owner?.Element ?? Document.Root;
        string local = Owner().LocalName + ".Resources";
        XamlElement? holder = Holder();
        if (holder is null)
        {
            string name = (Owner().Prefix.Length == 0 ? string.Empty : Owner().Prefix + ":") + local;
            Apply(XamlEditor.InsertElement(Document, Owner(), 0, $"<{name}>\n</{name}>"));
            holder = Holder()!;
        }

        XamlElement[] content = [.. holder.Elements.Where(e => !e.IsPropertyElement)];
        XamlElement target = content is [{ LocalName: "ResourceDictionary" } dictionary] ? dictionary : holder;
        return InsertMarkup(ItemFor(target), target.Elements.Count(e => !e.IsPropertyElement), markup);

        XamlElement? Holder() => Owner().Elements.FirstOrDefault(e => e.IsPropertyElement && e.LocalName == local);
    }

    /// <summary>The keys (x:Key) used anywhere in the document.</summary>
    internal HashSet<string> Keys() =>
        [.. Document.Elements.SelectMany(e => e.Attributes)
            .Where(a => a.Name.EndsWith(":Key", StringComparison.Ordinal) && IsXamlPrefix(a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)]))
            .Select(a => a.Value)];

    /// <summary>The prefix of the XAML language namespace (usually x), or null when the document does not declare it.</summary>
    internal string? XamlPrefix =>
        Document.Root.Attributes.FirstOrDefault(a => a.Name.StartsWith("xmlns:", StringComparison.Ordinal) && a.Value == XamlNamespace)?.Name["xmlns:".Length..];

    /// <summary>The prefix of the WPF namespace on the root ("" when it is the default), or null when it is not declared; reads only.</summary>
    internal string? WpfPrefix =>
        Document.Root.Attributes.FirstOrDefault(a => a.Value == WpfNamespace && (a.Name == "xmlns" || a.Name.StartsWith("xmlns:", StringComparison.Ordinal))) is { } wpf
            ? wpf.Name == "xmlns" ? string.Empty : wpf.Name["xmlns:".Length..]
            : null;

    /// <inheritdoc/>
    public override string WpfQualifier => WpfPrefix is { Length: > 0 } prefix ? prefix + ":" : string.Empty;

    /// <summary>Whether the document's default namespace is WPF's.</summary>
    internal bool WpfIsDefault => Document.Root.Attribute("xmlns")?.Value == WpfNamespace;

    /// <summary>
    /// The prefix declared for the CLR System namespace (sys), declaring <c>xmlns:sys="clr-namespace:System;assembly=mscorlib"</c>
    /// on the root when there is none.
    /// </summary>
    internal string SystemPrefix()
    {
        foreach (XamlAttribute a in Document.Root.Attributes.Where(a => a.Name.StartsWith("xmlns:", StringComparison.Ordinal)))
        {
            string[] parts = a.Value.Split(';');
            if (parts[0] == "clr-namespace:System" && (parts.Length == 1 || parts[1] is "assembly=mscorlib" or "assembly=System.Runtime" or "assembly=System.Private.CoreLib"))
            {
                return a.Name["xmlns:".Length..];
            }
        }

        string prefix = "sys";
        for (int n = 2; Document.Root.Attributes.Any(a => a.Name == "xmlns:" + prefix); n++)
        {
            prefix = "sys" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        Apply(XamlEditor.DeclareNamespace(Document, Document.Root, "xmlns:" + prefix, "clr-namespace:System;assembly=mscorlib"));
        return prefix;
    }

    internal void Track(XamlModelItem item)
    {
        tracked.RemoveAll(i => i != item && i.Start == item.Start);
        if (!tracked.Contains(item))
        {
            tracked.Add(item);
        }
    }

    /// <summary>
    /// The prefix for a type (the empty string for the WPF namespace when it is the default). A namespace the document
    /// does not declare yet is declared on the root (Phase 16r): a type of WPF's namespace takes the document's
    /// prefix for it; another type a namespace already declared for it (its assembly's <c>XmlnsDefinition</c> URI or its
    /// <c>clr-namespace</c>), else its assembly's <c>XmlnsDefinition</c> URI with the <c>XmlnsPrefix</c> it suggests, else
    /// its <c>clr-namespace</c> as <c>local</c>.
    /// </summary>
    internal string PrefixFor(Type type)
    {
        XamlElement root = Document.Root;
        if (type.Namespace?.StartsWith("System.Windows", StringComparison.Ordinal) == true)
        {
            XamlAttribute? wpf = root.Attributes.FirstOrDefault(a => a.Value == WpfNamespace && (a.Name == "xmlns" || a.Name.StartsWith("xmlns:", StringComparison.Ordinal)));
            if (wpf is not null)
            {
                return wpf.Name == "xmlns" ? string.Empty : wpf.Name["xmlns:".Length..];
            }
        }

        string clr = $"clr-namespace:{type.Namespace}";
        string assembly = type.Assembly.GetName().Name ?? string.Empty;
        string[] uris = XmlnsUris(type);
        foreach (XamlAttribute a in root.Attributes.Where(a => a.Name == "xmlns" || a.Name.StartsWith("xmlns:", StringComparison.Ordinal)))
        {
            string[] parts = a.Value.Split(';');
            if ((parts[0] == clr && (parts.Length == 1 || parts[1] == $"assembly={assembly}")) || uris.Contains(a.Value, StringComparer.Ordinal))
            {
                return a.Name == "xmlns" ? string.Empty : a.Name["xmlns:".Length..];
            }
        }

        // Not declared yet (a project or vendor control dropped from the toolbox): declare it on the root, beside the
        // other declarations. A type of the project's own assembly is written without an assembly, as in Visual
        // Studio's xmlns:local="clr-namespace:App" (WPF's markup compiler builds the project under a temporary name).
        bool own = localAssembly is not null && localAssembly.GetName().Name == assembly;
        string uri = uris.Length > 0 ? uris[0] : own ? clr : $"{clr};assembly={assembly}";
        string wanted = uris.Length > 0 ? SuggestedPrefix(type.Assembly, uri) ?? "local" : "local";
        string prefix = wanted;
        for (int n = 2; root.Attributes.Any(a => a.Name == "xmlns:" + prefix); n++)
        {
            prefix = wanted + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        Apply(XamlEditor.DeclareNamespace(Document, root, "xmlns:" + prefix, uri));
        return prefix;
    }

    /// <summary>
    /// Markup the designer generates in WPF's namespace (a control bound to data, Phase 9d), written with the document's
    /// prefix for it when WPF's is not the default (Phase 16r): element names, attached properties and WPF's markup
    /// extensions get the prefix; names that have one stay as they are.
    /// </summary>
    internal string WithWpfPrefix(string markup)
    {
        if (WpfPrefix is not { Length: > 0 } prefix)
        {
            return markup;
        }

        markup = System.Text.RegularExpressions.Regex.Replace(markup, @"<(/?)([A-Z][\w]*(?:\.[\w]+)?)(?=[\s/>])", $"<$1{prefix}:$2");
        markup = System.Text.RegularExpressions.Regex.Replace(markup, @"(\s)([A-Z][\w]*\.[\w]+)=", $"$1{prefix}:$2=");
        // Not after an escape: "{}{Binding}" is literal text, not a markup extension.
        return System.Text.RegularExpressions.Regex.Replace(markup, @"(?<!\{\})\{(Binding|StaticResource|DynamicResource|RelativeSource|TemplateBinding)\b", $"{{{prefix}:$1");
    }

    // The XAML namespaces an assembly maps a type's CLR namespace to (XmlnsDefinitionAttribute).
    private static string[] XmlnsUris(Type type)
    {
        try
        {
            return [.. type.Assembly.GetCustomAttributes<System.Windows.Markup.XmlnsDefinitionAttribute>()
                .Where(d => d.ClrNamespace == type.Namespace && (d.AssemblyName is null || d.AssemblyName == type.Assembly.GetName().Name))
                .Select(d => d.XmlNamespace)
                .Distinct(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is TypeLoadException or System.IO.FileNotFoundException or System.IO.FileLoadException or System.Reflection.CustomAttributeFormatException)
        {
            return [];
        }
    }

    // The prefix an assembly suggests for one of its XAML namespaces (XmlnsPrefixAttribute), when it is a valid name.
    private static string? SuggestedPrefix(System.Reflection.Assembly assembly, string uri)
    {
        string? prefix = assembly.GetCustomAttributes<System.Windows.Markup.XmlnsPrefixAttribute>().FirstOrDefault(p => p.XmlNamespace == uri)?.Prefix;
        if (prefix is not { Length: > 0 } || prefix is "x" or "d" or "mc" or "xml" or "xmlns")
        {
            return null;
        }

        try
        {
            return System.Xml.XmlConvert.VerifyNCName(prefix);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    internal bool IsXamlPrefix(string prefix) =>
        Document.Root.Attributes.Any(a => a.Name == $"xmlns:{prefix}" && a.Value == XamlNamespace);

    private void Close(Scope scope, bool commit)
    {
        ScopeState state = scopes.Pop();
        if (!commit)
        {
            Document = state.Document;
            tracked.RemoveAll(i => !state.Starts.ContainsKey(i));
            foreach ((XamlModelItem item, int start) in state.Starts)
            {
                item.Start = start;
                if (!tracked.Contains(item))
                {
                    tracked.Add(item);
                }
            }

            return;
        }

        if (scopes.Count == 0 && state.Document.Text != Document.Text)
        {
            Committed?.Invoke(new ModelCommit(scope.Description, state.Document.Text, Document.Text));
            Notify(scope.Description, state);
        }
    }

    /// <summary>
    /// Gets or sets what happens when a handler of <see cref="ModelService.ModelChanged"/> or of an item's
    /// <see cref="System.ComponentModel.INotifyPropertyChanged.PropertyChanged"/> throws, as
    /// <see cref="ContextItemManager.CallbackFailed"/>; with none, the exception goes to the code that completed the scope.
    /// </summary>
    public Func<Type, Exception, bool>? CallbackFailed { get; set; }

    /// <summary>
    /// Tells what an outermost scope changed (<see cref="ModelService.ModelChanged"/>, then each changed item's
    /// PropertyChanged): the items whose elements it inserted, those whose elements it removed, and the attributes
    /// and property elements it changed on the elements that stay, found by comparing the text before and after.
    /// </summary>
    private void Notify(string description, ScopeState state)
    {
        Dictionary<int, XamlElement> before = state.Document.Elements.ToDictionary(e => e.Span.Start);
        Dictionary<int, XamlElement> after = Document.Elements.ToDictionary(e => e.Span.Start);
        List<ModelItem> added = [.. tracked.Where(i => i.IsAttached && !state.Starts.ContainsKey(i) && after.TryGetValue(i.Start, out XamlElement? e) && !e.IsPropertyElement)];
        List<ModelItem> removed = [.. state.Starts.Where(s => !s.Key.IsAttached && before.TryGetValue(s.Value, out XamlElement? e) && !e.IsPropertyElement).Select(s => s.Key)];
        List<(XamlModelItem Item, ModelProperty Property)> changed = [];
        foreach ((XamlModelItem item, int start) in state.Starts)
        {
            if (!item.IsAttached || !before.TryGetValue(start, out XamlElement? old) || !after.TryGetValue(item.Start, out XamlElement? now) || now.IsPropertyElement)
            {
                continue;
            }

            foreach (string name in ChangedMembers(state.Document, old, Document, now))
            {
                changed.Add((item, item.Properties.Find(XamlModelItem.IdentifierOf(item, name))));
            }
        }

        // Told whenever the text changed, also when no item was added or removed and no property changed (an element
        // moved to another parent, text content edited).
        OnModelChanged(new ModelChangedEventArgs(description, added, removed, changed.Select(c => c.Property)), CallbackFailed);
        foreach ((XamlModelItem item, ModelProperty property) in changed)
        {
            item.NotifyPropertyChanged(property.Name, CallbackFailed);
        }
    }

    // The attributes (without namespace declarations and the designer's marker) and the property elements whose text
    // differs between two versions of an element.
    private static IEnumerable<string> ChangedMembers(XamlDocument oldDocument, XamlElement old, XamlDocument newDocument, XamlElement now)
    {
        static bool Member(string name) => !name.StartsWith("xmlns", StringComparison.Ordinal) && name != Marker;
        Dictionary<string, string> oldAttributes = old.Attributes.Where(a => Member(a.Name)).GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First().Value);
        Dictionary<string, string> newAttributes = now.Attributes.Where(a => Member(a.Name)).GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First().Value);
        Dictionary<string, string> oldElements = old.Elements.Where(e => e.IsPropertyElement).GroupBy(e => e.Name).ToDictionary(g => g.Key, g => oldDocument.Text.Substring(g.First().Span.Start, g.First().Span.Length));
        Dictionary<string, string> newElements = now.Elements.Where(e => e.IsPropertyElement).GroupBy(e => e.Name).ToDictionary(g => g.Key, g => newDocument.Text.Substring(g.First().Span.Start, g.First().Span.Length));
        IEnumerable<string> Differ(Dictionary<string, string> a, Dictionary<string, string> b) =>
            a.Keys.Union(b.Keys).Where(k => !a.TryGetValue(k, out string? x) || !b.TryGetValue(k, out string? y) || x != y);
        return Differ(oldAttributes, newAttributes).Concat(Differ(oldElements, newElements).Select(n => PropertyElementMember(now, n))).Distinct();
    }

    // A property element's member as an attribute would name it: Grid.RowDefinitions on a Grid is RowDefinitions.
    private static string PropertyElementMember(XamlElement owner, string name)
    {
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        string local = colon < 0 ? name : name[(colon + 1)..];
        int dot = local.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && local[..dot] == owner.LocalName ? local[(dot + 1)..] : name;
    }

    private sealed record ScopeState(XamlDocument Document, Dictionary<XamlModelItem, int> Starts);

    private sealed class Scope(XamlModelService service) : ModelEditingScope
    {
        protected override void OnComplete() => service.Close(this, commit: true);

        protected override void OnRevert() => service.Close(this, commit: false);
    }
}
