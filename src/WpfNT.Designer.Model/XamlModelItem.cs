// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.ComponentModel;
using System.Globalization;
using System.Windows;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>
/// A model item over an object element. It tracks its element by source offset across edits; a new item (from
/// <see cref="ModelService.CreateItem"/>) keeps its properties until it is inserted into the document.
/// </summary>
public sealed class XamlModelItem : ModelItem
{
    private readonly XamlModelService service;
    private readonly Type? newType;
    private readonly bool initializeDefaults;
    private readonly List<KeyValuePair<string, string>> pending = [];
    private Type? type;
    private bool inserted;

    internal XamlModelItem(XamlModelService service, XamlElement element, int loadIndex)
    {
        this.service = service;
        Start = element.Span.Start;
        LoadIndex = loadIndex;
    }

    internal XamlModelItem(XamlModelService service, Type type, bool initializeDefaults)
    {
        this.service = service;
        newType = type;
        this.type = type;
        this.initializeDefaults = initializeDefaults;
        Start = -1;
        LoadIndex = -1;
    }

    /// <summary>
    /// Gets the index of the element in the document the live views were loaded from, or -1 for an item created since.
    /// </summary>
    public int LoadIndex { get; }

    /// <summary>Gets the element's offset in the current text, or -1.</summary>
    public int Start { get; internal set; }

    /// <summary>Gets a value indicating whether the item is in the document.</summary>
    public bool IsAttached => Start >= 0;

    /// <summary>Gets the element in the current document.</summary>
    public XamlElement Element => service.ElementOf(this);

    /// <inheritdoc/>
    public override Type ItemType => type ??= service.ResolveType(Element);

    /// <inheritdoc/>
    public override string? Name
    {
        get
        {
            if (!IsAttached)
            {
                return pending.FirstOrDefault(p => p.Key is "x:Name" or "Name").Value;
            }

            XamlElement e = Element;
            string? name = e.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Name", StringComparison.Ordinal)
                && service.IsXamlPrefix(a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)]))?.Value ?? e.Attribute("Name")?.Value;
            return string.IsNullOrEmpty(name) ? null : name;
        }
    }

    /// <inheritdoc/>
    public override ModelItem? Parent
    {
        get
        {
            if (!IsAttached)
            {
                return null;
            }

            if (Inherited is not null && service.InheritedParentOf(this) is { } inheritedParent)
            {
                return inheritedParent;
            }

            XamlElement? p = Element.Parent;
            while (p is not null && p.IsPropertyElement)
            {
                p = p.Parent;
            }

            return p is null ? null : service.ItemFor(p);
        }
    }

    /// <summary>Gets the element of the base class that this one stands for (visual inheritance), or null.</summary>
    public InheritedElement? Inherited => IsAttached && service.Document.Inherited.Count > 0 ? service.Document.InheritedBy(Element) : null;

    /// <summary>
    /// Gets the type of the element this one is in. The parent of an inherited element may have no name, and so no
    /// element in the document: <see cref="Parent"/> is then the nearest one that has.
    /// </summary>
    internal Type? ParentType =>
        Inherited is not null && View?.PlatformObject is FrameworkElement live && LogicalTreeHelper.GetParent(live) is { } parent
            ? parent.GetType()
            : Parent?.ItemType;

    /// <inheritdoc/>
    public override ModelItem Root => service.Root;

    /// <inheritdoc/>
    public override ModelPropertyCollection Properties => new PropertyCollection(this);

    /// <inheritdoc/>
    public override ModelItemCollection Content => new ContentCollection(this);

    /// <inheritdoc/>
    public override ViewItem? View => IsAttached && LoadIndex >= 0 ? service.ViewOf(this) : null;

    /// <inheritdoc/>
    public override EditingContext Context => service.Context;

    /// <inheritdoc/>
    public override bool IsValid => IsAttached || (newType is not null && !inserted);

    internal XamlModelService Service => service;

    /// <inheritdoc/>
    public override ModelEditingScope BeginEdit(string description) => service.BeginEdit(description);

    internal void Detach() => Start = -1;

    /// <summary>Raises <see cref="ModelItem.PropertyChanged"/> (the model tells it once a scope completed).</summary>
    internal void NotifyPropertyChanged(string propertyName, Func<Type, Exception, bool>? failed) => OnPropertyChanged(propertyName, failed);

    /// <summary>
    /// The identifier of a member as written on the element (an attribute's name, <c>Grid.Row</c>), as
    /// <see cref="Properties"/> enumerates them: an attached property's owner is resolved through the schema.
    /// </summary>
    internal static PropertyIdentifier IdentifierOf(XamlModelItem item, string name)
    {
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        if (dot < 0)
        {
            return PropertyIdentifier.Of(name);
        }

        string ownerName = name[(colon + 1)..dot];
        Type? owner = item.IsAttached ? item.service.ResolveOwner(item.Element, name[..Math.Max(colon, 0)], ownerName) : null;
        return owner is null ? PropertyIdentifier.Of(name) : PropertyIdentifier.Attached(owner, name[(dot + 1)..]);
    }

    /// <inheritdoc/>
    public override void ChangeType(Type itemType)
    {
        ArgumentNullException.ThrowIfNull(itemType);
        EnsureValid();
        if (!IsAttached)
        {
            throw new InvalidOperationException("Insert the item into the document before changing its type.");
        }

        if (itemType == ItemType)
        {
            return;
        }

        if (Inherited is not null)
        {
            throw new InvalidOperationException($"The type of the inherited element '{Name}' cannot be changed.");
        }

        Type oldType = ItemType;
        service.Change($"Change {oldType.Name} to {itemType.Name}", () =>
        {
            // The prefix first: declaring a namespace on the root moves every offset after it.
            string prefix = service.PrefixFor(itemType);
            XamlElement e = Element;
            string oldOwner = e.LocalName;
            var edits = new List<SourceEdit>();
            foreach (XamlAttribute attribute in e.Attributes)
            {
                // Prefixed (x:Name, d:, mc:, xmlns) and attached (Grid.Row) attributes belong to no type: kept.
                if (!attribute.Name.Contains(':', StringComparison.Ordinal) && !attribute.Name.Contains('.', StringComparison.Ordinal)
                    && attribute.Name != "xmlns" && attribute.Name != XamlModelService.Marker && !service.HasMember(itemType, attribute.Name))
                {
                    edits.AddRange(XamlEditor.RemoveAttribute(service.Document, e, attribute.Name));
                }
            }

            // Property elements: the element's own (<Old.X>) are renamed to the new type when it has X, with the new type's
            // prefix; those qualified by a base class of the old type (<DataGridBoundColumn.ElementStyle>) stay when the
            // new type has that base class and the member; the others of the old type's hierarchy go. Attached
            // property elements (<Grid.Row>) and unknown owners are kept.
            bool removedElement = false;
            string qualifier = prefix.Length == 0 ? string.Empty : prefix + ":";
            foreach (XamlElement child in e.Elements.Where(c => c.IsPropertyElement))
            {
                int dot = child.LocalName.LastIndexOf('.');
                string ownerName = child.LocalName[..dot];
                string member = child.LocalName[(dot + 1)..];
                Type? owner = ownerName == oldOwner ? oldType : service.ResolveTypeName(child.NamespaceUri ?? XamlModelService.WpfNamespace, ownerName);
                if (owner is null || !owner.IsAssignableFrom(oldType))
                {
                    continue;
                }

                bool fits = owner.IsAssignableFrom(itemType) || ownerName == oldOwner;
                if (fits && service.HasMember(itemType, member))
                {
                    if (ownerName == oldOwner)
                    {
                        edits.AddRange(XamlEditor.RenameElement(service.Document, child, $"{qualifier}{itemType.Name}.{member}"));
                    }
                }
                else
                {
                    edits.AddRange(XamlEditor.RemoveElement(service.Document, child));
                    removedElement = true;
                }
            }

            edits.AddRange(XamlEditor.RenameElement(service.Document, e, prefix.Length == 0 ? itemType.Name : $"{prefix}:{itemType.Name}"));
            service.Apply(edits);
            type = null;

            // Left with nothing but whitespace after its property elements went: an empty element, as before the
            // designer expanded it.
            e = Element;
            if (removedElement && e.EndTag is { } end && e.Children.All(c => c is XamlText t && string.IsNullOrWhiteSpace(t.Value)))
            {
                int close = e.StartTag.Start + e.StartTag.Length - 1;
                service.Apply([new SourceEdit(close, end.Start + end.Length - close, "/>")]);
            }
        });
    }

    /// <summary>The attribute name a property is written under.</summary>
    internal string AttributeName(PropertyIdentifier id)
    {
        if (id.DeclaringType is null)
        {
            return id.Name;
        }

        string prefix = service.PrefixFor(id.DeclaringType);
        return prefix.Length == 0 ? $"{id.DeclaringType.Name}.{id.Name}" : $"{prefix}:{id.DeclaringType.Name}.{id.Name}";
    }

    internal string? GetAttribute(string name)
    {
        EnsureValid();
        return IsAttached ? Element.Attribute(name)?.Value : pending.FirstOrDefault(p => p.Key == name).Value;
    }

    private void EnsureValid()
    {
        if (!IsValid)
        {
            throw new InvalidOperationException($"The model item {ItemType.Name} is no longer in the document.");
        }
    }

    internal bool HasPropertyElement(PropertyIdentifier id)
    {
        if (!IsAttached)
        {
            return false;
        }

        XamlElement e = Element;
        string local = id.DeclaringType is null ? $"{e.LocalName}.{id.Name}" : $"{id.DeclaringType.Name}.{id.Name}";
        return e.Elements.Any(c => c.IsPropertyElement && c.LocalName == local);
    }

    /// <summary>The markup of a property set with a property element (its one object element, dedented), or null.</summary>
    internal string? PropertyElementMarkup(PropertyIdentifier id)
    {
        if (PropertyElementOf(id)?.Elements.ToArray() is not [{ } value])
        {
            return null;
        }

        string text = service.Document.Text.Substring(value.Span.Start, value.Span.Length).Replace("\r\n", "\n", StringComparison.Ordinal);
        int lineStart = service.Document.Text.LastIndexOf('\n', Math.Max(0, value.Span.Start - 1)) + 1;
        string indent = service.Document.Text[lineStart..value.Span.Start];
        return string.Join('\n', text.Split('\n').Select((l, i) => i > 0 && l.StartsWith(indent, StringComparison.Ordinal) ? l[indent.Length..] : l));
    }

    /// <summary>The one object element of a property set with a property element (Phase 16n's sub-rows), or null.</summary>
    internal XamlElement? PropertyElementObject(PropertyIdentifier id) =>
        PropertyElementOf(id)?.Elements.ToArray() is [{ IsPropertyElement: false } value] ? value : null;

    /// <summary>
    /// Sets a property to an object written as a property element (a gradient brush), replacing an attribute or an
    /// earlier property element; null removes it. The markup's nested lines are indented one level per depth with
    /// the document's indentation.
    /// </summary>
    internal void SetPropertyElement(PropertyIdentifier id, string? markup)
    {
        EnsureValid();
        service.Change($"Set {id.Name}", () =>
        {
            string attribute = AttributeName(id);
            if (Element.Attribute(attribute) is not null)
            {
                service.Apply(XamlEditor.RemoveAttribute(service.Document, Element, attribute));
            }

            if (PropertyElementOf(id) is { } existing)
            {
                service.Apply(XamlEditor.RemoveElement(service.Document, existing));
                if (markup is null)
                {
                    // Left with nothing but whitespace: back to an empty element, as it was before the designer
                    // expanded it for the property element.
                    XamlElement e = Element;
                    if (e.EndTag is { } end && e.Children.All(c => c is XamlText t && string.IsNullOrWhiteSpace(t.Value)))
                    {
                        int close = e.StartTag.Start + e.StartTag.Length - 1;
                        service.Apply([new SourceEdit(close, end.Start + end.Length - close, "/>")]);
                    }
                }
            }

            if (markup is null)
            {
                return;
            }

            string unit = XamlEditor.IndentUnit(service.Document);
            string prefix = Element.Prefix.Length == 0 ? string.Empty : Element.Prefix + ":";
            string name = prefix + PropertyElementName(id);
            // Nested lines come indented with a tab or four spaces per level; the document's own unit replaces them.
            IEnumerable<string> lines = markup.Replace("\r\n", "\n", StringComparison.Ordinal).Trim().Split('\n')
                .Select(l => unit + string.Concat(Enumerable.Repeat(unit, Depth(l))) + l.Trim());
            service.Apply(XamlEditor.InsertElement(service.Document, Element, 0, $"<{name}>\n{string.Join('\n', lines)}\n</{name}>"));
        });
    }

    private static int Depth(string line)
    {
        int depth = 0;
        int spaces = 0;
        foreach (char c in line)
        {
            if (c == '\t')
            {
                depth++;
            }
            else if (c == ' ' && ++spaces == 4)
            {
                depth++;
                spaces = 0;
            }
            else if (c != ' ')
            {
                break;
            }
        }

        return depth;
    }

    private string PropertyElementName(PropertyIdentifier id) => id.DeclaringType is null ? $"{Element.LocalName}.{id.Name}" : $"{id.DeclaringType.Name}.{id.Name}";

    private XamlElement? PropertyElementOf(PropertyIdentifier id)
    {
        if (!IsAttached)
        {
            return null;
        }

        string local = PropertyElementName(id);
        return Element.Elements.FirstOrDefault(c => c.IsPropertyElement && c.LocalName == local);
    }

    /// <summary>Sets an attribute by its qualified name (for example <c>d:DesignWidth</c>).</summary>
    /// <param name="name">The qualified attribute name.</param>
    /// <param name="value">The value, or null to remove it.</param>
    public void SetAttributeText(string name, string? value) => SetAttribute(name, value);

    internal void SetAttribute(string name, string? value)
    {
        EnsureValid();
        if (!IsAttached)
        {
            pending.RemoveAll(p => p.Key == name);
            if (value is not null)
            {
                pending.Add(new(name, value));
            }

            return;
        }

        service.Change($"Set {name}", () =>
        {
            XamlElement e = Element;
            service.Apply(value is null ? XamlEditor.RemoveAttribute(service.Document, e, name) : XamlEditor.SetAttribute(service.Document, e, name, value));
        });
    }

    /// <summary>The markup of a new item: <c>&lt;Type a="v"/&gt;</c> with its pending properties.</summary>
    internal string Markup(string mark)
    {
        string prefix = service.PrefixFor(newType!);
        string tag = prefix.Length == 0 ? newType!.Name : $"{prefix}:{newType!.Name}";
        IEnumerable<string> attributes = pending.Append(new(XamlModelService.Marker, mark))
            .Select(p => $" {p.Key}=\"{XamlEditor.EscapeAttribute(p.Value, '"')}\"");
        return $"<{tag}{string.Concat(attributes)}/>";
    }

    /// <summary>Called after a new item was inserted and re-attached.</summary>
    internal void OnInserted()
    {
        inserted = true;
        pending.Clear();
        if (initializeDefaults)
        {
            service.RunInitializer(this);
        }
    }

    /// <summary>Formats a value as XAML attribute text.</summary>
    internal static string? ToXaml(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "True" : "False",
        double d => d.ToString(CultureInfo.InvariantCulture),
        float f => f.ToString(CultureInfo.InvariantCulture),
        int or long or short or byte or decimal => Convert.ToString(value, CultureInfo.InvariantCulture),
        Enum e => e.ToString(),
        _ => TypeDescriptor.GetConverter(value).ConvertToInvariantString(value) ?? value.ToString(),
    };

    private sealed class Property(XamlModelItem item, PropertyIdentifier id) : ModelProperty
    {
        public override PropertyIdentifier Identifier => id;

        public override ModelItem Parent => item;

        public override bool IsSet => item.GetAttribute(item.AttributeName(id)) is not null || item.HasPropertyElement(id);

        public override string? SourceText => item.GetAttribute(item.AttributeName(id));

        // The content property written as the element's text (<Button>OK</Button>).
        private bool HasTextContent =>
            id.DeclaringType is null && item.IsAttached
            && item.ItemType.GetCustomAttributes(typeof(System.Windows.Markup.ContentPropertyAttribute), inherit: true).OfType<System.Windows.Markup.ContentPropertyAttribute>().FirstOrDefault()?.Name == id.Name
            && XamlEditor.HasTextContent(item.service.Document, item.Element);

        public override object? Value
        {
            get
            {
                if (item.PropertyElementObject(id) is { } element)
                {
                    // The one item of a collection property (<Grid.RowDefinitions> with one RowDefinition) is not its
                    // value, any more than its items are when it has several.
                    XamlModelItem child = item.service.ItemFor(element);
                    return PropertyType is { } collection && collection != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(collection)
                        && !collection.IsAssignableFrom(child.ItemType) ? null : child;
                }

                // An attribute, or the content property written as the element's text.
                string? source = SourceText ?? (HasTextContent ? XamlEditor.TextContentOf(item.service.Document, item.Element) : null);
                if (source is not { } text || text.StartsWith('{') || PropertyType is not { } type || type == typeof(string) || type == typeof(object))
                {
                    return source;
                }

                Type target = Nullable.GetUnderlyingType(type) ?? type;
                try
                {
                    if (target.IsEnum)
                    {
                        return Enum.Parse(target, text.Replace(' ', ','), ignoreCase: true);
                    }

                    TypeConverter converter = ConverterOf() ?? TypeDescriptor.GetConverter(target);
                    return converter.CanConvertFrom(typeof(string)) ? converter.ConvertFromInvariantString(text) : text;
                }
                catch (Exception e) when (e is FormatException or NotSupportedException or ArgumentException or InvalidOperationException or OverflowException or InvalidCastException)
                {
                    return text;
                }
            }
        }

        // The converter the property or the attached property's getter names ([TypeConverter]), or null.
        private TypeConverter? ConverterOf()
        {
            System.Reflection.ICustomAttributeProvider? member = id.DeclaringType is { } owner
                ? owner.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).FirstOrDefault(m => m.Name == "Get" + id.Name && m.GetParameters().Length == 1)
                : item.ItemType.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).FirstOrDefault(p => p.Name == id.Name && p.GetIndexParameters().Length == 0);
            TypeConverterAttribute? attribute = member?.GetCustomAttributes(typeof(TypeConverterAttribute), inherit: true).OfType<TypeConverterAttribute>().FirstOrDefault();
            return attribute is null || Type.GetType(attribute.ConverterTypeName) is not { } type ? null : Activator.CreateInstance(type) as TypeConverter;
        }

        public override object? ComputedValue
        {
            get
            {
                if (item.View?.PlatformObject is not { } live)
                {
                    return null;
                }

                if (id.DeclaringType is not null || live is DependencyObject)
                {
                    DependencyPropertyDescriptor? dp = DependencyPropertyDescriptor.FromName(id.Name, id.DeclaringType ?? live.GetType(), live.GetType());
                    if (dp is not null)
                    {
                        return dp.GetValue(live);
                    }
                }

                return TypeDescriptor.GetProperties(live)[id.Name]?.GetValue(live);
            }
        }

        public override void SetValue(object? value)
        {
            if (item.HasPropertyElement(id))
            {
                if (value is null)
                {
                    // Reset: the property element goes.
                    item.SetPropertyElement(id, null);
                    return;
                }

                // A value in place of a property element: the element goes, the attribute is written.
                item.service.Change($"Set {id.Name}", () =>
                {
                    item.SetPropertyElement(id, null);
                    item.SetAttribute(item.AttributeName(id), ToXaml(value));
                });
                return;
            }

            item.SetAttribute(item.AttributeName(id), ToXaml(value));
        }

        public override void ClearValue() => SetValue(null);

        public override ModelItemCollection Collection => new PropertyElementCollection(item, id);
    }

    /// <summary>The children of a property element such as &lt;Grid.RowDefinitions&gt;, created on first insert.</summary>
    private sealed class PropertyElementCollection(XamlModelItem owner, PropertyIdentifier id) : ModelItemCollection
    {
        private string LocalName => $"{(id.DeclaringType is null ? owner.Element.LocalName : id.DeclaringType.Name)}.{id.Name}";

        private XamlElement? PropertyElement => owner.IsAttached
            ? owner.Element.Elements.FirstOrDefault(e => e.IsPropertyElement && e.LocalName == LocalName)
            : null;

        private XamlElement[] Children => PropertyElement is { } p ? [.. p.Elements.Where(e => !e.IsPropertyElement)] : [];

        public override int Count => Children.Length;

        public override ModelItem this[int index] => owner.service.ItemFor(Children[index]);

        public override void Insert(int index, ModelItem child)
        {
            XamlModelService s = owner.service;
            s.Change($"Add to {id.Name}", () =>
            {
                if (PropertyElement is null)
                {
                    if (!owner.IsAttached)
                    {
                        throw new InvalidOperationException("Insert the element into the document before adding to its collections.");
                    }

                    string prefix = owner.Element.Prefix.Length == 0 ? string.Empty : owner.Element.Prefix + ":";
                    string name = prefix + LocalName;
                    s.Apply(XamlEditor.InsertElement(s.Document, owner.Element, 0, $"<{name}>\n</{name}>"));
                }

                var holder = s.ItemFor(PropertyElement!);
                holder.Content.Insert(index, child);
            });
        }

        public override bool Remove(ModelItem child)
        {
            if (PropertyElement is not { } p)
            {
                return false;
            }

            bool removed = false;
            owner.service.Change($"Remove from {id.Name}", () =>
            {
                removed = Holder(p).Content.Remove(child);
                if (removed && PropertyElement is { } left && !left.Elements.Any())
                {
                    // Created with the first item, removed with the last.
                    owner.service.Apply(XamlEditor.RemoveElement(owner.service.Document, left));
                }
            });
            return removed;
        }

        public override int IndexOf(ModelItem child) =>
            child is XamlModelItem c && c.IsAttached ? Array.FindIndex(Children, e => e.Span.Start == c.Start) : -1;

        public override IEnumerator<ModelItem> GetEnumerator() => Children.Select(owner.service.ItemFor).Cast<ModelItem>().GetEnumerator();

        private XamlModelItem Holder(XamlElement element) => owner.service.ItemFor(element);
    }

    private sealed class PropertyCollection(XamlModelItem item) : ModelPropertyCollection
    {
        public override ModelProperty Find(PropertyIdentifier identifier) => new Property(item, identifier);

        public override IEnumerator<ModelProperty> GetEnumerator()
        {
            IEnumerable<string> names = item.IsAttached
                ? item.Element.Attributes.Select(a => a.Name).Where(n => !n.StartsWith("xmlns", StringComparison.Ordinal) && n != XamlModelService.Marker)
                : item.pending.Select(p => p.Key);
            foreach (string name in names.ToArray())
            {
                int dot = name.IndexOf('.', StringComparison.Ordinal);
                int colon = name.IndexOf(':', StringComparison.Ordinal);
                if (dot < 0)
                {
                    yield return new Property(item, PropertyIdentifier.Of(colon < 0 ? name : name));
                    continue;
                }

                // Attached: resolve the owner type through the schema when possible.
                string ownerName = name[(colon + 1)..dot];
                Type? owner = item.IsAttached ? item.service.ResolveOwner(item.Element, name[..Math.Max(colon, 0)], ownerName) : null;
                yield return new Property(item, owner is null ? PropertyIdentifier.Of(name) : PropertyIdentifier.Attached(owner, name[(dot + 1)..]));
            }
        }
    }

    private sealed class ContentCollection(XamlModelItem item) : ModelItemCollection
    {
        private XamlElement[] Children => item.IsAttached ? [.. item.Element.Elements.Where(e => !e.IsPropertyElement)] : [];

        public override int Count => Children.Length;

        public override ModelItem this[int index] => item.service.ItemFor(Children[index]);

        public override void Insert(int index, ModelItem child)
        {
            ArgumentNullException.ThrowIfNull(child);
            if (child is not XamlModelItem c || c.service != item.service)
            {
                throw new ArgumentException("The item belongs to another document.", nameof(child));
            }

            if (!item.IsAttached)
            {
                throw new InvalidOperationException("Insert the parent into the document before adding children to it.");
            }

            XamlModelService s = item.service;
            string mark = $"i{Guid.NewGuid():N}";
            s.Change($"Add {c.ItemType.Name}", () =>
            {
                if (XamlEditor.HasTextContent(s.Document, item.Element))
                {
                    // A parent that shows text (Phase 16r): an inline host (TextBlock, Paragraph, a Span) keeps it
                    // as a Run and takes the new inline right after it; any other parent (a ContentControl's text
                    // content) has the text replaced, which the designer asks the user about first.
                    if (IsInlineHost(item.ItemType))
                    {
                        string run = s.PrefixFor(typeof(System.Windows.Documents.Run)) is { Length: > 0 } p ? $"{p}:Run" : "Run";
                        s.Apply(XamlEditor.WrapTextContent(s.Document, item.Element, run));
                        InsertAfterRun(c, mark);
                        return;
                    }

                    if (c.IsAttached || !s.ReplaceTextContent)
                    {
                        // Only a new element the user confirmed replaces text; a move or a paste never deletes it.
                        throw new InvalidOperationException($"{item.Element.Name} has text content; elements cannot be added to it.");
                    }

                    s.Apply(XamlEditor.RemoveTextContent(s.Document, item.Element));
                }

                if (c.IsAttached)
                {
                    s.Apply(XamlEditor.SetAttribute(s.Document, c.Element, XamlModelService.Marker, mark));
                    s.Apply(XamlEditor.MoveElement(s.Document, c.Element, item.Element, index));
                    s.Reattach(c, mark);
                }
                else if (c.IsValid)
                {
                    // The markup first: it may declare a namespace on the root, which moves every offset after it.
                    string markup = c.Markup(mark);
                    s.Apply(XamlEditor.InsertElement(s.Document, item.Element, index, markup));
                    s.Reattach(c, mark);
                    c.OnInserted();
                }
                else
                {
                    throw new InvalidOperationException($"The model item {c} is no longer valid.");
                }
            });
        }

        // TextBlock, Paragraph and the Spans (Bold, Italic, Hyperlink, ...): their content is inlines.
        internal static bool IsInlineHost(Type type) =>
            typeof(System.Windows.Controls.TextBlock).IsAssignableFrom(type)
            || typeof(System.Windows.Documents.Paragraph).IsAssignableFrom(type)
            || typeof(System.Windows.Documents.Span).IsAssignableFrom(type);

        // After WrapTextContent: the new (or moved) element goes right after the Run, with no whitespace between them.
        private void InsertAfterRun(XamlModelItem c, string mark)
        {
            XamlModelService s = item.service;
            if (c.IsAttached)
            {
                s.Apply(XamlEditor.SetAttribute(s.Document, c.Element, XamlModelService.Marker, mark));
                XamlElement moved = c.Element;
                string markup = s.Document.Text.Substring(moved.Span.Start, moved.Span.Length);
                IReadOnlyList<SourceEdit> remove = XamlEditor.RemoveElement(s.Document, moved);
                XamlElement run = item.Element.Elements.Single(e => !e.IsPropertyElement);
                s.Apply([.. remove, .. XamlEditor.InsertAfter(s.Document, run, markup)]);
                s.Reattach(c, mark);
            }
            else if (c.IsValid)
            {
                string markup = c.Markup(mark);
                XamlElement run = item.Element.Elements.Single(e => !e.IsPropertyElement);
                s.Apply(XamlEditor.InsertAfter(s.Document, run, markup));
                s.Reattach(c, mark);
                c.OnInserted();
            }
            else
            {
                throw new InvalidOperationException($"The model item {c} is no longer valid.");
            }
        }

        public override bool Remove(ModelItem child)
        {
            if (child is not XamlModelItem c || !c.IsAttached || c.Element.Parent?.Span.Start != item.Start)
            {
                return false;
            }

            item.service.Change($"Delete {c.ItemType.Name}", () => item.service.Apply(XamlEditor.RemoveElement(item.service.Document, c.Element)));
            return true;
        }

        public override int IndexOf(ModelItem child) =>
            child is XamlModelItem c && c.IsAttached ? Array.FindIndex(Children, e => e.Span.Start == c.Start) : -1;

        public override IEnumerator<ModelItem> GetEnumerator() => Children.Select(item.service.ItemFor).Cast<ModelItem>().GetEnumerator();
    }
}
