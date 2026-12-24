// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Xaml;
using System.Xaml.Schema;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>
/// Visual inheritance: a document whose root is a class with XAML of its own (<c>&lt;local:BaseWindow x:Class="App.OrderWindow"&gt;</c>).
/// The root's constructor loads the base XAML; an element of the document that has the name of an inherited element
/// changes that one instead of creating another. WPF NT does the same when the application runs
/// (docs/VISUAL-INHERITANCE.md there). The loader has its own version because the project may use a WPF NT package
/// without it, and because problems are shown here instead of thrown.
/// </summary>
public static partial class XamlLoader
{
    private const BindingFlags DeclaredFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly ConcurrentDictionary<Type, (string Name, Type Type, bool IsPrivate, Type Class)[]> InheritedNames = new();

    /// <summary>The document with the elements that its root inherits (<see cref="InheritedElements.Extend"/>).</summary>
    /// <param name="document">The document as it is saved.</param>
    /// <param name="baseUri">The document's location; null when it has none.</param>
    /// <returns>The extended document, or the same one when its root inherits none.</returns>
    public static XamlDocument WithInheritedElements(XamlDocument document, Uri? baseUri)
    {
        ArgumentNullException.ThrowIfNull(document);
        Assembly? local = LocalAssemblyFor(baseUri is { IsFile: true } ? baseUri.LocalPath : null);
        if (RefusedMarkup(document.Text, baseUri is { IsFile: true } ? baseUri.LocalPath : null).Count > 0
            || TypeOf(document.Root.NamespaceUri, document.Root.LocalName, local) is not { } type || !HasXaml(type))
        {
            return document;
        }

        var elements = new List<InheritedElement>();
        foreach ((string name, Type elementType, bool isPrivate, Type declaring) in NamesOf(type))
        {
            if (TypeNameIn(document.Root, elementType, local) is var (typeName, ns, declaration))
            {
                elements.Add(new InheritedElement(name, typeName, ns, isPrivate, declaring.Name) { Declaration = declaration });
            }
        }

        return InheritedElements.Extend(document, elements);
    }

    private static Type? TypeOf(string? ns, string name, Assembly? local)
    {
        try
        {
            return ns is null ? null : System.Windows.Markup.XamlReader.GetWpfSchemaContext().GetXamlType(new XamlTypeName(WithLocalAssembly(ns, local), name))?.UnderlyingType;
        }
        catch (Exception e) when (e is IOException or BadImageFormatException or TypeLoadException or XamlSchemaException or ArgumentException)
        {
            return null;
        }
    }

    // A class compiled from XAML has the field that its InitializeComponent sets.
    private static bool IsXamlClass(Type type) =>
        typeof(IComponentConnector).IsAssignableFrom(type) && type.GetField("_contentLoaded", DeclaredFields)?.FieldType == typeof(bool);

    private static bool HasXaml(Type? type)
    {
        for (; type is not null && type != typeof(object); type = type.BaseType)
        {
            if (IsXamlClass(type))
            {
                return true;
            }
        }

        return false;
    }

    // The named elements an instance of the type has, containers before what is in them. The type's code runs once for this;
    // the surface host is restarted when the project is built again.
    private static (string Name, Type Type, bool IsPrivate, Type Class)[] NamesOf(Type type)
    {
        if (InheritedNames.TryGetValue(type, out var known))
        {
            return known;
        }

        object? instance;
        try
        {
            instance = type.IsAbstract ? null : Activator.CreateInstance(type);
        }
        catch (Exception e) when (e is TargetInvocationException or MemberAccessException or TypeInitializationException)
        {
            return []; // the load reports it
        }

        if (instance is not DependencyObject root || NameScope.GetNameScope(root) is not IEnumerable<KeyValuePair<string, object>> scope)
        {
            return [];
        }

        var names = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        foreach ((string name, object element) in scope)
        {
            if (element is FrameworkElement && element != instance)
            {
                names.TryAdd(element, name);
            }
        }

        var found = new List<(string, Type, bool, Type)>();
        void Add(object element)
        {
            if (names.Remove(element, out string? name) && NearestPublic(element.GetType()) is { } visible)
            {
                (bool isPrivate, Type declaring) = Declaration(type, name);
                found.Add((name, visible, isPrivate, declaring));
            }
        }

        void Visit(object element)
        {
            Add(element);
            if (element is DependencyObject d)
            {
                foreach (object child in LogicalTreeHelper.GetChildren(d))
                {
                    Visit(child);
                }
            }
        }

        Visit(root);
        foreach (object element in names.Keys.ToArray())
        {
            Add(element); // not in the logical tree (a context menu)
        }

        return InheritedNames[type] = [.. found];
    }

    // Where the generated field of a name is declared, and whether only that class can use it.
    private static (bool IsPrivate, Type Class) Declaration(Type type, string name)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            if (t.GetField(name, DeclaredFields) is { } field)
            {
                return (field.IsPrivate, t);
            }
        }

        return (false, type);
    }

    private static Type? NearestPublic(Type? type)
    {
        while (type is not null && (!type.IsVisible || type.IsNested || type.IsGenericType))
        {
            type = type.BaseType;
        }

        return type;
    }

    // How the document writes a type: with a prefix it has, or with a declaration on the element.
    private static (string Name, string Namespace, string? Declaration)? TypeNameIn(XamlElement root, Type type, Assembly? local)
    {
        foreach (XamlAttribute a in root.Attributes.Where(a => a.Name == "xmlns" || a.Name.StartsWith("xmlns:", StringComparison.Ordinal)))
        {
            if (TypeOf(a.Value, type.Name, local) == type)
            {
                return (a.Name == "xmlns" ? type.Name : $"{a.Name["xmlns:".Length..]}:{type.Name}", a.Value, null);
            }
        }

        string ns = $"clr-namespace:{type.Namespace};assembly={type.Assembly.GetName().Name}";
        if (TypeOf(ns, type.Name, local) != type)
        {
            return null;
        }

        string prefix = "local";
        for (int n = 2; root.Attribute("xmlns:" + prefix) is not null; n++)
        {
            prefix = "local" + n.ToString(CultureInfo.InvariantCulture);
        }

        return ($"{prefix}:{type.Name}", ns, $"xmlns:{prefix}=\"{ns}\"");
    }

    // The nodes of a derived root: read into a tree, rewritten and written over an instance of the base class. The
    // object writer sees an inherited element as a member of its parent whose value is the existing object.
    private static object BuildInherited(XamlXmlReader reader, XamlSchemaContext schema, XamlDocument document, Func<int, int, XamlElement?> elementAt,
        Dictionary<object, XamlElement> nodes, Uri? baseUri, Action<XamlElement?> setCurrent, List<LoadDiagnostic> diagnostics)
    {
        ObjectNode root = ReadNodes(reader, elementAt) ?? throw new InvalidOperationException("The document produced no object.");
        setCurrent(root.Element);
        object instance = Activator.CreateInstance(root.Type!.UnderlyingType)!;
        nodes[instance] = document.Root;
        if (instance is FrameworkElement view && HasClass(document.Root) && view.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
        {
            view.Style = null; // as in Build: an implicit style for the base type does not apply to the document's class
        }

        root.Instance = instance;
        INameScope? names = instance is DependencyObject d ? NameScope.GetNameScope(d) : null;
        new InheritanceRewriter(document, names, schema, nodes, diagnostics, setCurrent).Rewrite(root);

        XamlElement? pending = null;
        var writer = new XamlObjectWriter(schema, new XamlObjectWriterSettings
        {
            SourceBamlUri = baseUri,
            RootObjectInstance = instance,
            ExternalNameScope = names,
            RegisterNamesOnExternalNamescope = names is not null,
            AfterBeginInitHandler = (_, e) =>
            {
                if (pending is not null && e.Instance is not null)
                {
                    nodes[e.Instance] = pending;
                }
            },
        });
        root.Write(writer, element =>
        {
            pending = element;
            setCurrent(element);
        });
        writer.Close();
        return instance;
    }

    private static ObjectNode? ReadNodes(XamlXmlReader reader, Func<int, int, XamlElement?> elementAt)
    {
        var objects = new Stack<ObjectNode>();
        List<NamespaceDeclaration>? namespaces = null;
        ObjectNode? root = null;
        int skip = 0;
        while (reader.Read())
        {
            if (skip > 0)
            {
                skip += reader.NodeType switch
                {
                    XamlNodeType.StartMember or XamlNodeType.StartObject or XamlNodeType.GetObject => 1,
                    XamlNodeType.EndMember or XamlNodeType.EndObject => -1,
                    _ => 0,
                };
                continue;
            }

            switch (reader.NodeType)
            {
                case XamlNodeType.NamespaceDeclaration:
                    (namespaces ??= []).Add(reader.Namespace);
                    break;
                case XamlNodeType.StartObject or XamlNodeType.GetObject:
                    bool starts = reader.NodeType == XamlNodeType.StartObject;
                    var node = new ObjectNode
                    {
                        Type = starts ? reader.Type : null,
                        Element = starts ? elementAt(reader.LineNumber, reader.LinePosition) : null,
                        Namespaces = namespaces,
                        Line = reader.LineNumber,
                        Position = reader.LinePosition,
                    };
                    namespaces = null;
                    if (objects.Count > 0)
                    {
                        objects.Peek().Members[^1].Items.Add(node);
                    }

                    root ??= node;
                    objects.Push(node);
                    break;
                case XamlNodeType.EndObject:
                    objects.Pop();
                    break;
                case XamlNodeType.StartMember when Skip(reader.Member):
                    skip = 1;
                    break;
                case XamlNodeType.StartMember:
                    objects.Peek().Members.Add(new MemberNode(reader.Member) { Line = reader.LineNumber, Position = reader.LinePosition });
                    break;
                case XamlNodeType.Value:
                    objects.Peek().Members[^1].Items.Add(reader.Value);
                    break;
            }
        }

        return root;
    }

    /// <summary>An object of the markup: a new one, or without a type the value of the member it is in.</summary>
    private sealed class ObjectNode
    {
        public XamlType? Type { get; init; }

        public XamlElement? Element { get; init; }

        public List<NamespaceDeclaration>? Namespaces { get; init; }

        public List<MemberNode> Members { get; } = [];

        public int Line { get; init; }

        public int Position { get; init; }

        /// <summary>Gets or sets the object, for the root and for an inherited element.</summary>
        public object? Instance { get; set; }

        public string? Name => Members.FirstOrDefault(IsName)?.Items is [string name] ? name : null;

        public bool IsName(MemberNode member) =>
            member.Member == XamlLanguage.Name || (Type?.GetAliasedProperty(XamlLanguage.Name) is { } alias && member.Member == alias);

        public void Write(XamlObjectWriter writer, Action<XamlElement?> starting)
        {
            writer.SetLineInfo(Line, Position);
            foreach (NamespaceDeclaration declaration in Namespaces ?? [])
            {
                writer.WriteNamespace(declaration);
            }

            if (Element is not null)
            {
                starting(Element);
            }

            if (Type is null)
            {
                writer.WriteGetObject();
            }
            else
            {
                writer.WriteStartObject(Type);
            }

            foreach (MemberNode member in Members)
            {
                writer.SetLineInfo(member.Line, member.Position);
                writer.WriteStartMember(member.Member);
                foreach (object? item in member.Items)
                {
                    if (item is ObjectNode node)
                    {
                        node.Write(writer, starting);
                    }
                    else
                    {
                        writer.WriteValue(item);
                    }
                }

                writer.WriteEndMember();
            }

            writer.WriteEndObject();
        }
    }

    private sealed class MemberNode(XamlMember member, params object?[] items)
    {
        public XamlMember Member { get; } = member;

        public List<object?> Items { get; } = [.. items];

        public int Line { get; init; }

        public int Position { get; init; }
    }

    private sealed class InheritanceRewriter(XamlDocument document, INameScope? names, XamlSchemaContext schema, Dictionary<object, XamlElement> nodes,
        List<LoadDiagnostic> diagnostics, Action<XamlElement?> setCurrent)
    {
        public void Rewrite(ObjectNode node)
        {
            // Changes of inherited elements that stay where they are, applied after the members of this object.
            var changes = new List<MemberNode>();
            var order = new ChildOrder();
            for (int i = 0; i < node.Members.Count; i++)
            {
                MemberNode member = node.Members[i];
                if (node.Instance is not null)
                {
                    KeepInheritedResources(node.Instance, member);
                }

                bool hadItems = member.Items.Count > 0;
                RewriteItems(node, member, member, changes, order);
                if (hadItems && member.Items.Count == 0)
                {
                    node.Members.RemoveAt(i--);
                }
            }

            node.Members.AddRange(changes);
            if (order.Used)
            {
                node.Members.Add(new MemberNode(new ArrangeMember(order, schema), 0));
            }
        }

        // owner: the object that has the member (not a collection that is one of its values).
        // slot: the member of the owner that all of this is in.
        private void RewriteItems(ObjectNode owner, MemberNode slot, MemberNode member, List<MemberNode> changes, ChildOrder order)
        {
            for (int i = 0; i < member.Items.Count; i++)
            {
                if (member.Items[i] is not ObjectNode item)
                {
                    continue;
                }

                if (item.Type is null)
                {
                    // The collection that the member already has.
                    bool hadMembers = item.Members.Count > 0;
                    for (int j = 0; j < item.Members.Count; j++)
                    {
                        MemberNode inner = item.Members[j];
                        bool hadItems = inner.Items.Count > 0;
                        RewriteItems(owner, slot, inner, changes, order);
                        if (hadItems && inner.Items.Count == 0)
                        {
                            item.Members.RemoveAt(j--);
                        }
                    }

                    if (hadMembers && item.Members.Count == 0)
                    {
                        member.Items.RemoveAt(i--);
                    }

                    continue;
                }

                // Names in there are not names of this markup.
                if (item.Type.IsNameScope)
                {
                    continue;
                }

                string? name = item.Name;
                object? instance = string.IsNullOrEmpty(name) ? null : names?.FindName(name);
                if (instance is not null)
                {
                    setCurrent(item.Element);
                    item.Instance = instance;
                    item.Members.RemoveAll(item.IsName);
                    if (item.Element is not null)
                    {
                        nodes[instance] = item.Element;
                    }

                    if (Problem(item, name!, instance) is { } problem)
                    {
                        // Shown as the base class has it.
                        XamlElement at = item.Element ?? document.Root;
                        (int line, int column) = document.Position(at.Span.Start);
                        if (!diagnostics.Any(d => d.Message == problem))
                        {
                            diagnostics.Add(new LoadDiagnostic(problem, at, line, column));
                        }

                        member.Items.RemoveAt(i--);
                        continue;
                    }
                }

                MemberNode? index = item.Members.Find(m => IsChildIndex(m.Member));
                if (index is not null)
                {
                    item.Members.Remove(index);
                }

                Rewrite(item);

                if (index is not null)
                {
                    order.Used = true;
                    if (index.Items is not [{ } position] || !int.TryParse(Convert.ToString(position, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out int at))
                    {
                        throw new FormatException("x:ChildIndex must be a number from 0.");
                    }

                    item.Members.Add(new MemberNode(new ChildIndexMember(order, slot.Member, schema), at));
                }

                if (instance is null)
                {
                    continue;
                }

                if (owner.Instance is null)
                {
                    // Placed in a new element: it moves there.
                    InheritedSiblings.Detach(instance, name!);
                    member.Items[i] = instance;
                }
                else
                {
                    // Under an element that exists: it stays where the base class has it.
                    member.Items.RemoveAt(i--);
                }

                if (item.Members.Count > 0)
                {
                    var change = new ObjectNode { Element = item.Element, Namespaces = item.Namespaces, Line = item.Line, Position = item.Position };
                    change.Members.AddRange(item.Members);
                    changes.Add(new MemberNode(new InheritedElementMember(name!, instance, item.Type, schema), change) { Line = item.Line, Position = item.Position });
                }
            }
        }

        // A directive that this WPF NT may not know yet: it is recognized by its name.
        private static bool IsChildIndex(XamlMember member) =>
            member is { IsDirective: true, Name: "ChildIndex" } && member.PreferredXamlNamespace == XamlLanguage.Xaml2006Namespace;

        // Resources added to an element that has some: they go into a dictionary of their own, on top of the inherited one,
        // so that they can use keys that the base class uses, too.
        private static void KeepInheritedResources(object instance, MemberNode member)
        {
            if (member.Items is [ObjectNode { Type: null }] && member.Member.Type.UnderlyingType == typeof(ResourceDictionary) && !member.Member.IsReadOnly
                && member.Member.Invoker.GetValue(instance) is ResourceDictionary inherited && (inherited.Count > 0 || inherited.MergedDictionaries.Count > 0))
            {
                var resources = new ResourceDictionary();
                resources.MergedDictionaries.Add(inherited);
                member.Member.Invoker.SetValue(instance, resources);
            }
        }

        private string? Problem(ObjectNode node, string name, object instance)
        {
            if (!node.Type!.UnderlyingType.IsInstanceOfType(instance))
            {
                return $"The inherited element '{name}' is a {instance.GetType().Name}; its type cannot be changed to {node.Type.Name}.";
            }

            return node.Members.Count > 0 && document.Inherited.FirstOrDefault(e => e.Name == name) is { IsReadOnly: true } element
                ? $"The inherited element '{name}' is private in {element.DeclaringClass} and cannot be changed."
                : null;
        }
    }

    /// <summary>A member of the node stream that is not one of the object it is set on.</summary>
    private abstract class NodeMember(string name, XamlType type, XamlSchemaContext schema) : XamlMember(name, schema.GetXamlType(typeof(object)), isAttachable: false)
    {
        protected virtual object? GetValue(object target) => null;

        protected virtual void SetValue(object target, int value)
        {
        }

        protected override XamlType LookupType() => type;

        protected override XamlMemberInvoker LookupInvoker() => new NodeMemberInvoker(this);

        protected override ICustomAttributeProvider? LookupCustomAttributeProvider() => null;

        protected override XamlValueConverter<XamlDeferringLoader>? LookupDeferringLoader() => null;

        protected override XamlValueConverter<System.ComponentModel.TypeConverter>? LookupTypeConverter() => null;

        protected override XamlValueConverter<System.Windows.Markup.ValueSerializer>? LookupValueSerializer() => null;

        protected override IList<XamlMember>? LookupDependsOn() => null;

        protected override MemberInfo? LookupUnderlyingMember() => null;

        protected override MethodInfo? LookupUnderlyingGetter() => null;

        protected override MethodInfo? LookupUnderlyingSetter() => null;

        protected override bool LookupIsUnknown() => false;

        protected override bool LookupIsAmbient() => false;

        protected override bool LookupIsEvent() => false;

        protected override bool LookupIsReadOnly() => false;

        protected override bool LookupIsWriteOnly() => false;

        protected override bool LookupIsReadPublic() => true;

        protected override bool LookupIsWritePublic() => true;

        private sealed class NodeMemberInvoker(NodeMember member) : XamlMemberInvoker
        {
            public override object GetValue(object instance) => member.GetValue(instance)!;

            public override void SetValue(object instance, object value) => member.SetValue(instance, (int)value);
        }
    }

    /// <summary>Has an inherited element as its value, so that the markup in it changes that element.</summary>
    private sealed class InheritedElementMember(string name, object instance, XamlType type, XamlSchemaContext schema) : NodeMember(name, type, schema)
    {
        protected override object GetValue(object target) => instance;
    }

    private sealed class ChildOrder
    {
        public bool Used { get; set; }

        public List<(object Child, int Index, XamlMember Slot)> Items { get; } = [];
    }

    /// <summary><c>x:ChildIndex</c>: notes the position, which is set once the parent has all its children.</summary>
    private sealed class ChildIndexMember(ChildOrder order, XamlMember slot, XamlSchemaContext schema) : NodeMember("ChildIndex", XamlLanguage.Int32, schema)
    {
        protected override void SetValue(object target, int value) => order.Items.Add((target, value, slot));
    }

    private sealed class ArrangeMember(ChildOrder order, XamlSchemaContext schema) : NodeMember("ChildOrder", XamlLanguage.Int32, schema)
    {
        protected override void SetValue(object target, int value)
        {
            foreach ((object child, int index, XamlMember slot) in order.Items)
            {
                IList? siblings = slot.IsDirective ? target as IList : slot.Invoker.GetValue(target) as IList;
                if (siblings is null || !siblings.Contains(child))
                {
                    siblings = InheritedSiblings.Find(child);
                }

                InheritedSiblings.Move(siblings, child, index);
            }
        }
    }

    /// <summary>The place of an inherited element among the children of its parent.</summary>
    private static class InheritedSiblings
    {
        public static IList? Find(object child)
        {
            object? parent = GetParent(child);
            return parent is not null && GetContentProperty(parent)?.GetValue(parent) is IList siblings && siblings.Contains(child) ? siblings : null;
        }

        public static void Move(IList? siblings, object child, int index)
        {
            if (siblings is null || siblings.IsReadOnly || siblings.IsFixedSize)
            {
                return;
            }

            int current = siblings.IndexOf(child);
            index = Math.Min(index, siblings.Count - 1);
            if (current >= 0 && current != index)
            {
                siblings.RemoveAt(current);
                siblings.Insert(index, child);
            }
        }

        // Takes the element out of its parent, so that another one can have it.
        public static void Detach(object child, string name)
        {
            object? parent = GetParent(child);
            if (parent is null)
            {
                return;
            }

            if (parent is HeaderedContentControl content && ReferenceEquals(content.Header, child))
            {
                content.ClearValue(HeaderedContentControl.HeaderProperty);
                return;
            }

            if (parent is HeaderedItemsControl items && ReferenceEquals(items.Header, child))
            {
                items.ClearValue(HeaderedItemsControl.HeaderProperty);
                return;
            }

            PropertyInfo? property = GetContentProperty(parent);
            object? value = property?.GetValue(parent);
            if (value is IList siblings && siblings.Contains(child))
            {
                siblings.Remove(child);
            }
            else if (ReferenceEquals(value, child) && property!.CanWrite)
            {
                property.SetValue(parent, null);
            }
            else
            {
                throw new InvalidOperationException($"The inherited element '{name}' cannot be taken out of its {parent.GetType().Name}.");
            }
        }

        private static object? GetParent(object child) => child is DependencyObject element ? LogicalTreeHelper.GetParent(element) : null;

        private static PropertyInfo? GetContentProperty(object parent)
        {
            string? name = parent.GetType().GetCustomAttribute<ContentPropertyAttribute>(inherit: true)?.Name;
            return string.IsNullOrEmpty(name) ? null : parent.GetType().GetProperty(name);
        }
    }
}
