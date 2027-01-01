// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Windows;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>A member of a data type, as the data panel and the binding editor list it.</summary>
/// <param name="Name">The property name.</param>
/// <param name="TypeName">The type as C# writes it (<c>string</c>, <c>List&lt;Order&gt;</c>).</param>
/// <param name="Kind"><c>scalar</c> (bound to one control), <c>object</c> (has members) or <c>collection</c>.</param>
/// <param name="ItemTypeName">The item type of a collection, if known.</param>
/// <param name="IsReadOnly">Whether the property has no public setter.</param>
public sealed record BindingMember(string Name, string TypeName, string Kind, string? ItemTypeName, bool IsReadOnly);

/// <summary>The design-time data context of an element.</summary>
/// <param name="Type">The context's type, or null when it is not known.</param>
/// <param name="Source"><c>designInstance</c> (<c>d:DataContext</c>), <c>object</c> (a <c>DataContext</c> object element),
/// <c>binding</c> (a <c>DataContext</c> binding into the outer context), <c>unknown</c> (another <c>DataContext</c> value) or <c>none</c>.</param>
/// <param name="DeclaredOn">The element that sets it, or -1.</param>
/// <param name="Top">The element whose context the binding paths start from (the nearest one that is not a binding), or -1.</param>
/// <param name="Prefix">The path from <paramref name="Top"/>'s context to this one (empty when they are the same).</param>
public sealed record DataContextInfo(Type? Type, string Source, int DeclaredOn, int Top, string Prefix);

/// <summary>A keyed resource in scope of an element (Phase 9d): for the binding editor's converter and source lists.</summary>
/// <param name="Key">The <c>x:Key</c>.</param>
/// <param name="TypeName">The resource's type name, as written.</param>
/// <param name="IsConverter">Whether the type implements <see cref="System.Windows.Data.IValueConverter"/>.</param>
/// <param name="DeclaredOn">The element whose resources hold it.</param>
public sealed record ResourceEntry(string Key, string TypeName, bool IsConverter, int DeclaredOn);

/// <summary>
/// Data binding at design time (Phase 9d): the data context an element sees (from <c>d:DataContext</c> with
/// <c>d:DesignInstance</c>, a <c>DataContext</c> object element, or a <c>DataContext</c> binding into the outer
/// context), the members of a data type, setting <c>d:DataContext</c> with minimal edits, and the markup of controls
/// bound to a member.
/// </summary>
public static class DataBindings
{
    /// <summary>The design-time namespace (<c>d:</c>).</summary>
    public const string DesignNamespace = XamlLoader.DesignNamespace;

    /// <summary>The markup compatibility namespace (<c>mc:</c>).</summary>
    public const string CompatibilityNamespace = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private const string XmlnsPrefix = "xmlns:";

    /// <summary>The data context an element sees.</summary>
    /// <param name="item">The element.</param>
    /// <returns>The context.</returns>
    public static DataContextInfo ContextOf(XamlModelItem item) => ContextOf(item, null);

    /// <summary>The data context an element sees, with <c>d:DesignData</c> files resolved against the document's path.</summary>
    /// <param name="item">The element.</param>
    /// <param name="documentPath">The document's path (sample data files are relative to it), or null.</param>
    /// <returns>The context.</returns>
    public static DataContextInfo ContextOf(XamlModelItem item, string? documentPath)
    {
        ArgumentNullException.ThrowIfNull(item);
        return ContextOf(item.Service, item.Element, documentPath);
    }

    /// <summary>
    /// The item type of an ItemsControl's <c>ItemsSource</c> binding, from the design-time data context it sees (Phase
    /// 16q: the sample item of an item template being edited), or null when it is not known.
    /// </summary>
    /// <param name="owner">The ItemsControl.</param>
    /// <param name="documentPath">The document's path, or null.</param>
    /// <returns>The item type.</returns>
    public static Type? ItemsSourceItemType(XamlModelItem owner, string? documentPath)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return ItemsSourceItemType(owner.Service, owner.Element, documentPath);
    }

    /// <summary>
    /// The keyed resources in scope of an element: its own and its ancestors' <c>Resources</c> (nearest first; a key
    /// hidden by a nearer one is left out).
    /// </summary>
    /// <param name="item">The element.</param>
    /// <param name="assignableTo">When set, only resources whose type fits a property of this type (Phase 15b).</param>
    /// <returns>The resources.</returns>
    public static ResourceEntry[] Resources(XamlModelItem item, Type? assignableTo = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ResourceEntry>();
        for (XamlElement? e = item.Element; e is not null; e = ObjectParent(e))
        {
            foreach ((string key, XamlElement value) in KeyedResources(e))
            {
                if (!seen.Add(key))
                {
                    continue;
                }

                Type type = item.Service.ResolveType(value);
                if (assignableTo is not null && !(Nullable.GetUnderlyingType(assignableTo) ?? assignableTo).IsAssignableFrom(type))
                {
                    continue;
                }

                result.Add(new ResourceEntry(key, value.LocalName, typeof(System.Windows.Data.IValueConverter).IsAssignableFrom(type), e.Index));
            }
        }

        return [.. result];
    }

    /// <summary>The members of a data type: properties of plain types in declaration order, of elements by name.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The members.</returns>
    public static BindingMember[] Members(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        IEnumerable<PropertyInfo> properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.GetMethod is { IsPublic: true });
        properties = typeof(DependencyObject).IsAssignableFrom(type)
            ? properties.OrderBy(p => p.Name, StringComparer.Ordinal)
            : properties.OrderBy(p => Depth(p.DeclaringType!)).ThenBy(p => p.MetadataToken);
        return [.. properties
            .GroupBy(p => p.Name, StringComparer.Ordinal)
            .Select(g => g.First())
            .Select(p =>
            {
                string kind = KindOf(p.PropertyType, out Type? itemType);
                return new BindingMember(p.Name, Friendly(p.PropertyType), kind, itemType is null ? null : Friendly(itemType), p.SetMethod is not { IsPublic: true });
            })];
    }

    /// <summary>The type at a property path (<c>Customer.Orders[0].Total</c>), or null when a step is not found.</summary>
    /// <param name="root">The type the path starts from.</param>
    /// <param name="path">The path; empty is the root.</param>
    /// <returns>The type.</returns>
    public static Type? TypeAt(Type root, string path)
    {
        ArgumentNullException.ThrowIfNull(root);
        Type? type = root;
        // WPF's current-item step (Lines/Product: the current item's Product) is an item step (Phase 16q).
        path = (path ?? string.Empty).Replace("/", "[0].", StringComparison.Ordinal);
        foreach (string raw in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string step = raw;
            int indexers = 0;
            while (step.EndsWith(']') && step.LastIndexOf('[') is int open && open >= 0)
            {
                step = step[..open];
                indexers++;
            }

            if (step.Length > 0)
            {
                PropertyInfo? p = type!.GetProperty(step, BindingFlags.Public | BindingFlags.Instance);
                type = p?.PropertyType;
            }

            for (int i = 0; i < indexers && type is not null; i++)
            {
                _ = KindOf(type, out Type? item);
                type = item;
            }

            if (type is null)
            {
                return null;
            }
        }

        return type;
    }

    /// <summary>
    /// Sets (or with a null type removes) the element's <c>d:DataContext</c> to a <c>d:DesignInstance</c> of a type. The
    /// root gets the <c>d</c> and <c>mc</c> namespaces and <c>mc:Ignorable="d"</c> when it does not have them, and the
    /// type's CLR namespace when it is not declared; each is one attribute added, nothing else changes.
    /// </summary>
    /// <param name="item">The element.</param>
    /// <param name="type">The data type, or null to remove the design-time context.</param>
    public static void SetDesignContext(XamlModelItem item, Type? type)
    {
        ArgumentNullException.ThrowIfNull(item);
        XamlModelService s = item.Service;
        s.Change(type is null ? "Remove design-time data context" : $"Set design-time data context to {type.Name}", () =>
        {
            XamlAttribute? existing = item.Element.Attributes.FirstOrDefault(a => IsDesignContext(item.Element, a));
            if (type is null)
            {
                if (existing is not null)
                {
                    item.SetAttribute(existing.Name, null);
                }

                return;
            }

            string d = EnsureNamespace(s, DesignNamespace, "d");
            string mc = EnsureNamespace(s, CompatibilityNamespace, "mc");
            XamlElement root = s.Document.Root;
            string ignorable = root.Attribute($"{mc}:Ignorable")?.Value ?? string.Empty;
            if (!ignorable.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(d, StringComparer.Ordinal))
            {
                s.Apply(XamlEditor.DeclareNamespace(s.Document, root, $"{mc}:Ignorable", ignorable.Length == 0 ? d : $"{ignorable} {d}"));
            }

            string prefix = s.PrefixFor(type);
            string reference = prefix.Length == 0 ? type.Name : $"{prefix}:{type.Name}";
            bool creatable = !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) is not null;
            string value = $"{{{d}:DesignInstance Type={reference}{(creatable ? ", IsDesignTimeCreatable=True" : string.Empty)}}}";
            existing = item.Element.Attributes.FirstOrDefault(a => IsDesignContext(item.Element, a));
            if (existing is not null && existing.Name != $"{d}:DataContext")
            {
                item.SetAttribute(existing.Name, null);
            }

            item.SetAttribute($"{d}:DataContext", value);
        });
    }

    /// <summary>
    /// The markup of a control bound to a member of a data type: a text box (a text block when read-only), a check box
    /// for a Boolean, a data grid with a column per member for a collection of objects (a list box for other
    /// collections), and for an object (or the empty path: the context itself) a grid of labels and inputs, one row
    /// per scalar member.
    /// </summary>
    /// <param name="contextType">The type of the data context the path starts from.</param>
    /// <param name="path">The path of the member; empty for the context itself.</param>
    /// <param name="indent">One level of indentation, as the document uses.</param>
    /// <param name="sourceKey">A resource the binding reads from (<c>Source={StaticResource key}</c>; Phase 16q), or null for the data context.</param>
    /// <returns>The markup, the size of the new element and the undo description; null when the path is not found.</returns>
    public static (string Markup, Size Size, string Description)? BoundMarkup(Type contextType, string path, string indent, string? sourceKey = null)
    {
        ArgumentNullException.ThrowIfNull(contextType);
        path = (path ?? string.Empty).Trim();
        Type? type = TypeAt(contextType, path);
        if (type is null)
        {
            return null;
        }

        string name = path.Length == 0 ? contextType.Name : path[(path.LastIndexOfAny(['.', '/']) + 1)..];
        PropertyInfo? property = path.Length == 0 ? null : PropertyAt(contextType, path);
        bool readOnly = property is not null && property.SetMethod is not { IsPublic: true };
        string binding = sourceKey is null ? $"{{Binding {path}}}" : $"{{Binding {path}, Source={{StaticResource {sourceKey}}}}}";
        string kind = KindOf(type, out Type? itemType);
        if (path.Length > 0 && kind == "scalar")
        {
            Type u = Nullable.GetUnderlyingType(type) ?? type;
            return u == typeof(bool)
                ? ($"<CheckBox Content=\"{Escape(Label(name))}\" IsChecked=\"{Escape(readOnly ? binding.Insert(binding.Length - 1, ", Mode=OneWay") : binding)}\"{(readOnly ? " IsEnabled=\"False\"" : string.Empty)}/>", new Size(120, 20), $"Bind {name}")
                : readOnly
                    ? ($"<TextBlock Text=\"{Escape(binding)}\"/>", new Size(120, 20), $"Bind {name}")
                    : ($"<TextBox Text=\"{Escape(binding)}\"/>", new Size(120, 24), $"Bind {name}");
        }

        if (kind == "collection")
        {
            if (itemType is null || KindOf(itemType, out _) != "object")
            {
                return ($"<ListBox ItemsSource=\"{Escape(binding)}\"/>", new Size(160, 100), $"Bind {name}");
            }

            var grid = new StringBuilder();
            grid.Append(CultureInfo.InvariantCulture, $"<DataGrid ItemsSource=\"{Escape(binding)}\" AutoGenerateColumns=\"False\">\n");
            grid.Append(CultureInfo.InvariantCulture, $"{indent}<DataGrid.Columns>\n");
            foreach (BindingMember m in Members(itemType).Where(m => m.Kind == "scalar"))
            {
                Type? mt = itemType.GetProperty(m.Name)?.PropertyType;
                string column = (Nullable.GetUnderlyingType(mt!) ?? mt) == typeof(bool) ? "DataGridCheckBoxColumn" : "DataGridTextColumn";
                string columnBinding = m.IsReadOnly ? $"{{Binding {m.Name}, Mode=OneWay}}" : $"{{Binding {m.Name}}}";
                grid.Append(CultureInfo.InvariantCulture, $"{indent}{indent}<{column} Header=\"{Escape(Label(m.Name))}\" Binding=\"{Escape(columnBinding)}\"{(m.IsReadOnly ? " IsReadOnly=\"True\"" : string.Empty)}/>\n");
            }

            grid.Append(CultureInfo.InvariantCulture, $"{indent}</DataGrid.Columns>\n</DataGrid>");
            return (grid.ToString(), new Size(300, 160), $"Bind {name}");
        }

        // Details: a label and an input per scalar member, in a two-column grid.
        BindingMember[] fields = [.. Members(type).Where(m => m.Kind == "scalar")];
        if (fields.Length == 0)
        {
            return ($"<TextBlock Text=\"{Escape(binding)}\"/>", new Size(120, 20), $"Bind {name}");
        }

        var details = new StringBuilder();
        details.Append(path.Length == 0 ? "<Grid>\n" : $"<Grid DataContext=\"{Escape(binding)}\">\n");
        details.Append(CultureInfo.InvariantCulture, $"{indent}<Grid.ColumnDefinitions>\n{indent}{indent}<ColumnDefinition Width=\"Auto\"/>\n{indent}{indent}<ColumnDefinition Width=\"*\"/>\n{indent}</Grid.ColumnDefinitions>\n");
        details.Append(CultureInfo.InvariantCulture, $"{indent}<Grid.RowDefinitions>\n");
        foreach (BindingMember _ in fields)
        {
            details.Append(CultureInfo.InvariantCulture, $"{indent}{indent}<RowDefinition Height=\"Auto\"/>\n");
        }

        details.Append(CultureInfo.InvariantCulture, $"{indent}</Grid.RowDefinitions>\n");
        for (int row = 0; row < fields.Length; row++)
        {
            BindingMember m = fields[row];
            string r = row.ToString(CultureInfo.InvariantCulture);
            string field = Escape($"{{Binding {m.Name}}}");
            Type? mt = type.GetProperty(m.Name)?.PropertyType;
            string input = (Nullable.GetUnderlyingType(mt!) ?? mt) == typeof(bool)
                ? m.IsReadOnly
                    ? $"<CheckBox Grid.Row=\"{r}\" Grid.Column=\"1\" Margin=\"3\" VerticalAlignment=\"Center\" IsEnabled=\"False\" IsChecked=\"{Escape($"{{Binding {m.Name}, Mode=OneWay}}")}\"/>"
                    : $"<CheckBox Grid.Row=\"{r}\" Grid.Column=\"1\" Margin=\"3\" VerticalAlignment=\"Center\" IsChecked=\"{field}\"/>"
                : m.IsReadOnly
                    ? $"<TextBlock Grid.Row=\"{r}\" Grid.Column=\"1\" Margin=\"3\" VerticalAlignment=\"Center\" Text=\"{field}\"/>"
                    : $"<TextBox Grid.Row=\"{r}\" Grid.Column=\"1\" Margin=\"3\" Text=\"{field}\"/>";
            details.Append(CultureInfo.InvariantCulture, $"{indent}<Label Grid.Row=\"{r}\" Grid.Column=\"0\" Content=\"{Escape(Label(m.Name))}:\"/>\n");
            details.Append(CultureInfo.InvariantCulture, $"{indent}{input}\n");
        }

        details.Append("</Grid>");
        return (details.ToString(), new Size(280, (fields.Length * 30) + 4), path.Length == 0 ? $"Add details of {name}" : $"Bind {name}");
    }

    /// <summary>
    /// The path to bind from an element, for a member listed for another element (the data panel lists the context
    /// of the selection; the drop target may be inside an element whose <c>DataContext</c> binds deeper). Returns the
    /// path unchanged when the two contexts do not start from the same element.
    /// </summary>
    /// <param name="listedFor">The context the member was listed for.</param>
    /// <param name="path">The member's path from that context.</param>
    /// <param name="target">The context of the element the binding goes on.</param>
    /// <returns>The path from the target's context.</returns>
    public static string Rebase(DataContextInfo listedFor, string path, DataContextInfo target)
    {
        ArgumentNullException.ThrowIfNull(listedFor);
        ArgumentNullException.ThrowIfNull(target);
        if (listedFor.Top != target.Top)
        {
            return path;
        }

        string full = Join(listedFor.Prefix, path);
        if (target.Prefix.Length == 0)
        {
            return full;
        }

        return full == target.Prefix ? string.Empty
            : full.StartsWith(target.Prefix + ".", StringComparison.Ordinal) ? full[(target.Prefix.Length + 1)..]
            : path;
    }

    /// <summary>
    /// Where a dropped member binds from when the drop target's data context does not start from the context it was
    /// listed for (Phase 16q): inside an item template whose items are the listed collection (<c>Lines/Product</c> into
    /// the ItemTemplate of <c>ItemsSource="{Binding Lines}"</c>), the path from the item; a member the target's own
    /// context has, its path there; else, when the listed context is a resource, the path with
    /// <c>Source={StaticResource key}</c>, as Visual Studio's Data Sources panel binds. Null when it cannot be reached.
    /// </summary>
    /// <param name="item">The element the member was listed for.</param>
    /// <param name="path">The member's path from that element's context.</param>
    /// <param name="target">The element the bound control goes into.</param>
    /// <param name="documentPath">The document's path, or null.</param>
    /// <returns>The context type the path starts from, the path and the resource key of a Source, or null.</returns>
    public static (Type Context, string Path, string? SourceKey)? RebaseOutside(XamlModelItem item, string path, XamlModelItem target, string? documentPath)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(target);
        XamlModelService s = item.Service;
        DataContextInfo listed = ContextOf(s, item.Element, documentPath);
        DataContextInfo to = ContextOf(s, target.Element, documentPath);
        string full = Join(listed.Prefix, path ?? string.Empty);

        // The item template of an items control whose ItemsSource is a collection of the listed context.
        if (to.Source == "template" && to.Type is not null && to.DeclaredOn >= 0)
        {
            XamlElement template = s.Document.Elements[to.DeclaredOn];
            for (XamlElement? owner = ObjectParent(template); owner is not null; owner = ObjectParent(owner))
            {
                if (owner.Attribute("ItemsSource")?.Value is not { } items)
                {
                    continue;
                }

                DataContextInfo ownerContext = ContextOf(s, owner, documentPath);
                if (BindingPath(items) is string itemsPath && ownerContext.Top == listed.Top)
                {
                    string collection = Join(ownerContext.Prefix, itemsPath);
                    foreach (string step in new[] { "/", "[0].", "." })
                    {
                        if (full.StartsWith(collection + step, StringComparison.Ordinal) && full[(collection.Length + step.Length)..] is { Length: > 0 } rest && TypeAt(to.Type, rest) is not null)
                        {
                            return (to.Type, rest, null);
                        }
                    }
                }

                break;
            }
        }

        // The same member of the same type (or of a base or derived one), reached from the target's own context; a member
        // that only has the same name (Order.Name into a Customer context) is not it.
        if (to.Type is not null && listed.Type is not null && path is { Length: > 0 }
            && (to.Type.IsAssignableFrom(listed.Type) || listed.Type.IsAssignableFrom(to.Type)) && TypeAt(to.Type, path) is not null)
        {
            return (to.Type, path, null);
        }

        if (listed.Type is not null && listed.Source is "resource" or "collectionView" && listed.DeclaredOn >= 0
            && s.Document.Elements[listed.DeclaredOn].Attribute("DataContext")?.Value is { } reference
            && ParseExtension(reference) is { Name: "StaticResource" or "DynamicResource" } resource
            && (resource.Positional.FirstOrDefault() ?? resource.Named.FirstOrDefault(n => n.Key == "ResourceKey").Value) is string key
            && TypeAt(listed.Type, full) is not null)
        {
            return (listed.Type, full, key);
        }

        return null;
    }

    /// <summary>
    /// Splits a markup extension (<c>{Binding Name, Mode=TwoWay}</c>) into its name, positional arguments and named
    /// arguments (values as written, nested extensions kept whole), or null when the text is not one.
    /// </summary>
    /// <param name="text">The attribute value.</param>
    /// <returns>The parts.</returns>
    public static (string Name, string[] Positional, (string Key, string Value)[] Named)? ParseExtension(string text)
    {
        string t = (text ?? string.Empty).Trim();
        if (t.Length < 2 || t[0] != '{' || t[^1] != '}' || t.StartsWith("{}", StringComparison.Ordinal))
        {
            return null;
        }

        string body = t[1..^1].Trim();
        int space = 0;
        while (space < body.Length && !char.IsWhiteSpace(body[space]) && body[space] != ',')
        {
            space++;
        }

        string name = body[..space];
        var positional = new List<string>();
        var named = new List<(string, string)>();
        foreach (string part in SplitTopLevel(body[space..]))
        {
            int eq = TopLevelEquals(part);
            if (eq < 0)
            {
                positional.Add(Unquote(part));
            }
            else
            {
                named.Add((part[..eq].Trim(), Unquote(part[(eq + 1)..].Trim())));
            }
        }

        return (name, [.. positional], [.. named]);
    }

    // ------------------------------------------------------------ context resolution

    private static DataContextInfo ContextOf(XamlModelService s, XamlElement element, string? documentPath)
    {
        for (XamlElement? e = element; e is not null; e = ObjectParent(e))
        {
            // Inside an item template the context is the item: the template's DataType, or the item type of the
            // ItemsSource of the items control that owns the template.
            if (e != element && e.LocalName is "DataTemplate" or "HierarchicalDataTemplate")
            {
                return new DataContextInfo(TemplateItemType(s, e, documentPath), "template", e.Index, e.Index, string.Empty);
            }

            if (e.Attributes.FirstOrDefault(a => IsDesignContext(e, a)) is { } design)
            {
                bool data = ParseExtension(design.Value) is { } ext && ext.Name.EndsWith("DesignData", StringComparison.Ordinal);
                return new DataContextInfo(data ? DesignDataType(s, design.Value, documentPath) : DesignInstanceType(s, e, design.Value), data ? "designData" : "designInstance", e.Index, e.Index, string.Empty);
            }

            if (e.Attribute("DataContext") is { } attribute)
            {
                if (BindingPath(attribute.Value) is string path)
                {
                    XamlElement? outer = ObjectParent(e);
                    DataContextInfo parent = outer is null ? new DataContextInfo(null, "none", -1, -1, string.Empty) : ContextOf(s, outer, documentPath);
                    Type? type = parent.Type is null ? null : TypeAt(parent.Type, path);
                    return new DataContextInfo(type, "binding", e.Index, parent.Top, Join(parent.Prefix, path));
                }

                // {StaticResource key}: a CollectionViewSource with d:DesignSource (bindings see its current item), or an object.
                if (ParseExtension(attribute.Value) is { Name: "StaticResource" or "DynamicResource" } resource
                    && (resource.Positional.FirstOrDefault() ?? resource.Named.FirstOrDefault(n => n.Key == "ResourceKey").Value) is string key
                    && FindResource(e, key) is { } value)
                {
                    if (value.LocalName == "CollectionViewSource")
                    {
                        XamlAttribute? source = value.Attributes.FirstOrDefault(a => IsDesignAttribute(value, a, "DesignSource"));
                        return new DataContextInfo(source is null ? null : DesignInstanceType(s, value, source.Value), "collectionView", e.Index, e.Index, string.Empty);
                    }

                    Type type = s.ResolveType(value);
                    return new DataContextInfo(type == typeof(object) ? null : type, "resource", e.Index, e.Index, string.Empty);
                }

                return new DataContextInfo(null, "unknown", e.Index, e.Index, string.Empty);
            }

            XamlElement? property = e.Elements.FirstOrDefault(c => c.IsPropertyElement && c.LocalName.EndsWith(".DataContext", StringComparison.Ordinal));
            if (property is not null)
            {
                XamlElement? value = property.Elements.FirstOrDefault();
                Type? type = value is null ? null : s.ResolveType(value);
                return new DataContextInfo(type == typeof(object) ? null : type, value is null ? "unknown" : "object", e.Index, e.Index, string.Empty);
            }
        }

        return new DataContextInfo(null, "none", -1, -1, string.Empty);
    }

    private static Type? TemplateItemType(XamlModelService s, XamlElement template, string? documentPath)
    {
        if (template.Attribute("DataType") is { } dataType)
        {
            string reference = ParseExtension(dataType.Value) is { } ext
                ? ext.Positional.FirstOrDefault() ?? ext.Named.FirstOrDefault(n => n.Key == "TypeName").Value ?? string.Empty
                : dataType.Value;
            return ResolveReference(s, template, reference);
        }

        // The nearest ancestor that binds ItemsSource (an ItemsControl, or the DataGrid of a template column).
        for (XamlElement? owner = ObjectParent(template); owner is not null; owner = ObjectParent(owner))
        {
            if (owner.Attribute("ItemsSource") is not null)
            {
                return ItemsSourceItemType(s, owner, documentPath);
            }
        }

        return null;
    }

    private static Type? ItemsSourceItemType(XamlModelService s, XamlElement owner, string? documentPath)
    {
        if (owner.Attribute("ItemsSource") is not { } items)
        {
            return null;
        }

        DataContextInfo context = ContextOf(s, owner, documentPath);
        if (BindingPath(items.Value) is not string path || context.Type is null)
        {
            return null;
        }

        Type? collection = TypeAt(context.Type, path);
        return collection is not null && KindOf(collection, out Type? item) == "collection" ? item : null;
    }

    // d:DataContext="{d:DesignData Source=SampleData/Order.xaml}": the type of the sample file's root element.
    private static Type? DesignDataType(XamlModelService s, string value, string? documentPath)
    {
        if (ParseExtension(value) is not { } ext || documentPath is null)
        {
            return null;
        }

        string? source = ext.Named.FirstOrDefault(n => n.Key == "Source").Value ?? ext.Positional.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        try
        {
            string file = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(documentPath) ?? string.Empty, source));
            XamlDocument sample = XamlDocument.Load(System.IO.File.ReadAllBytes(file));
            string? ns = NamespaceOf(sample.Root, sample.Root.Prefix);
            return ns is null ? null : s.ResolveTypeName(ns, sample.Root.LocalName);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or XamlSyntaxException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static Type? ResolveReference(XamlModelService s, XamlElement scope, string reference)
    {
        int colon = reference.IndexOf(':', StringComparison.Ordinal);
        string? ns = NamespaceOf(scope, colon < 0 ? string.Empty : reference[..colon]);
        return ns is null ? null : s.ResolveTypeName(ns, colon < 0 ? reference : reference[(colon + 1)..]);
    }

    private static IEnumerable<(string Key, XamlElement Value)> KeyedResources(XamlElement e)
    {
        foreach (XamlElement property in e.Elements.Where(c => c.IsPropertyElement && c.LocalName.EndsWith(".Resources", StringComparison.Ordinal)))
        {
            IEnumerable<XamlElement> entries = property.Elements.ToArray() is [{ LocalName: "ResourceDictionary" } dictionary] ? dictionary.Elements : property.Elements;
            foreach (XamlElement entry in entries.Where(x => !x.IsPropertyElement))
            {
                XamlAttribute? key = entry.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Key", StringComparison.Ordinal)
                    && NamespaceOf(entry, a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)]) == "http://schemas.microsoft.com/winfx/2006/xaml");
                if (key is not null)
                {
                    yield return (key.Value, entry);
                }
            }
        }
    }

    private static XamlElement? FindResource(XamlElement from, string key)
    {
        for (XamlElement? e = from; e is not null; e = ObjectParent(e))
        {
            foreach ((string k, XamlElement value) in KeyedResources(e))
            {
                if (k == key)
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static bool IsDesignAttribute(XamlElement e, XamlAttribute a, string name)
    {
        int colon = a.Name.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && a.Name[(colon + 1)..] == name && !a.Name.StartsWith("xmlns", StringComparison.Ordinal)
            && NamespaceOf(e, a.Name[..colon]) == DesignNamespace;
    }

    private static XamlElement? ObjectParent(XamlElement e)
    {
        XamlElement? p = e.Parent;
        while (p is not null && p.IsPropertyElement)
        {
            p = p.Parent;
        }

        return p;
    }

    private static bool IsDesignContext(XamlElement e, XamlAttribute a)
    {
        int colon = a.Name.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && a.Name[(colon + 1)..] == "DataContext" && !a.Name.StartsWith("xmlns", StringComparison.Ordinal)
            && NamespaceOf(e, a.Name[..colon]) == DesignNamespace;
    }

    private static string? NamespaceOf(XamlElement e, string prefix)
    {
        string name = prefix.Length == 0 ? "xmlns" : XmlnsPrefix + prefix;
        for (XamlElement? x = e; x is not null; x = x.Parent)
        {
            if (x.Attribute(name) is { } a)
            {
                return a.Value;
            }
        }

        return null;
    }

    // {d:DesignInstance Type=local:Vm, IsDesignTimeCreatable=True}, {d:DesignInstance local:Vm}, Type={x:Type local:Vm}
    private static Type? DesignInstanceType(XamlModelService s, XamlElement scope, string value)
    {
        if (ParseExtension(value) is not { } ext || !ext.Name.EndsWith("DesignInstance", StringComparison.Ordinal))
        {
            return null;
        }

        string? reference = ext.Named.FirstOrDefault(n => n.Key == "Type").Value ?? ext.Positional.FirstOrDefault();
        if (reference is not null && ParseExtension(reference) is { } typeExtension && typeExtension.Name.EndsWith("Type", StringComparison.Ordinal))
        {
            reference = typeExtension.Named.FirstOrDefault(n => n.Key == "TypeName").Value ?? typeExtension.Positional.FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        return ResolveReference(s, scope, reference);
    }

    private static string? BindingPath(string value)
    {
        if (ParseExtension(value) is not { } ext || ext.Name != "Binding" || ext.Named.Any(n => n.Key is "ElementName" or "RelativeSource" or "Source"))
        {
            return null;
        }

        return ext.Named.FirstOrDefault(n => n.Key == "Path").Value ?? ext.Positional.FirstOrDefault() ?? string.Empty;
    }

    /// <summary>Declares the design-time namespace and makes its prefix ignorable when that is missing.</summary>
    /// <param name="model">The document.</param>
    /// <returns>The prefix.</returns>
    internal static string EnsureDesignPrefix(XamlModelService model)
    {
        string d = EnsureNamespace(model, DesignNamespace, "d");
        string mc = EnsureNamespace(model, CompatibilityNamespace, "mc");
        string ignorable = model.Document.Root.Attribute($"{mc}:Ignorable")?.Value ?? string.Empty;
        if (!ignorable.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(d, StringComparer.Ordinal))
        {
            model.Apply(XamlEditor.DeclareNamespace(model.Document, model.Document.Root, $"{mc}:Ignorable", ignorable.Length == 0 ? d : $"{ignorable} {d}"));
        }

        return d;
    }

    internal static string EnsureNamespace(XamlModelService s, string uri, string preferred)
    {
        XamlElement root = s.Document.Root;
        if (root.Attributes.FirstOrDefault(a => a.Name.StartsWith(XmlnsPrefix, StringComparison.Ordinal) && a.Value == uri) is { } declared)
        {
            return declared.Name[XmlnsPrefix.Length..];
        }

        string prefix = preferred;
        for (int n = 2; root.Attribute(XmlnsPrefix + prefix) is not null; n++)
        {
            prefix = preferred + n.ToString(CultureInfo.InvariantCulture);
        }

        s.Apply(XamlEditor.DeclareNamespace(s.Document, root, XmlnsPrefix + prefix, uri));
        return prefix;
    }

    // ------------------------------------------------------------ types

    private static string KindOf(Type type, out Type? itemType)
    {
        itemType = null;
        Type u = Nullable.GetUnderlyingType(type) ?? type;
        if (u.IsPrimitive || u.IsEnum || u == typeof(string) || u == typeof(decimal) || u == typeof(DateTime) || u == typeof(DateTimeOffset)
            || u == typeof(TimeSpan) || u == typeof(Guid) || u == typeof(Uri) || u == typeof(object) || u == typeof(DateOnly) || u == typeof(TimeOnly)
            || u.Namespace?.StartsWith("System.Windows", StringComparison.Ordinal) == true)
        {
            return "scalar";
        }

        if (typeof(IEnumerable).IsAssignableFrom(u))
        {
            itemType = u.IsArray ? u.GetElementType()
                : u.GetInterfaces().Append(u).FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
            return "collection";
        }

        return "object";
    }

    private static PropertyInfo? PropertyAt(Type root, string path)
    {
        path = path.Replace("/", "[0].", StringComparison.Ordinal);
        int dot = path.LastIndexOf('.');
        Type? owner = dot < 0 ? root : TypeAt(root, path[..dot]);
        string last = dot < 0 ? path : path[(dot + 1)..];
        return last.Contains('[', StringComparison.Ordinal) ? null : owner?.GetProperty(last, BindingFlags.Public | BindingFlags.Instance);
    }

    private static int Depth(Type t)
    {
        int depth = 0;
        for (Type? b = t.BaseType; b is not null; b = b.BaseType)
        {
            depth++;
        }

        return -depth;
    }

    private static string Friendly(Type t)
    {
        if (Nullable.GetUnderlyingType(t) is { } u)
        {
            return Friendly(u) + "?";
        }

        if (t.IsArray)
        {
            return Friendly(t.GetElementType()!) + "[]";
        }

        if (t.IsGenericType)
        {
            string name = t.Name[..t.Name.IndexOf('`', StringComparison.Ordinal)];
            return $"{name}<{string.Join(", ", t.GetGenericArguments().Select(Friendly))}>";
        }

        return Type.GetTypeCode(t) switch
        {
            TypeCode.Boolean => "bool",
            TypeCode.Byte => "byte",
            TypeCode.Char => "char",
            TypeCode.Decimal => "decimal",
            TypeCode.Double => "double",
            TypeCode.Int16 => "short",
            TypeCode.Int32 => "int",
            TypeCode.Int64 => "long",
            TypeCode.SByte => "sbyte",
            TypeCode.Single => "float",
            TypeCode.String => "string",
            TypeCode.UInt16 => "ushort",
            TypeCode.UInt32 => "uint",
            TypeCode.UInt64 => "ulong",
            _ => t == typeof(object) ? "object" : t.Name,
        };
    }

    // "FirstName" -> "First Name"
    private static string Label(string name)
    {
        var b = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1]))))
            {
                b.Append(' ');
            }

            b.Append(name[i]);
        }

        return b.ToString();
    }

    private static string Join(string prefix, string path) =>
        prefix.Length == 0 ? path : path.Length == 0 ? prefix : $"{prefix}.{path}";

    private static string Escape(string value) => XamlEditor.EscapeAttribute(value, '"');

    private static IEnumerable<string> SplitTopLevel(string text)
    {
        int depth = 0;
        char quote = '\0';
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            switch (c)
            {
                case '\'' or '"':
                    quote = c;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    if (text[start..i].Trim() is { Length: > 0 } piece)
                    {
                        yield return piece;
                    }

                    start = i + 1;
                    break;
            }
        }

        if (text[start..].Trim() is { Length: > 0 } last)
        {
            yield return last;
        }
    }

    private static int TopLevelEquals(string part)
    {
        int depth = 0;
        for (int i = 0; i < part.Length; i++)
        {
            switch (part[i])
            {
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    break;
                case '=' when depth == 0:
                    return i;
            }
        }

        return -1;
    }

    private static string Unquote(string value)
    {
        string v = value.Trim();
        return v.Length >= 2 && (v[0] == '\'' || v[0] == '"') && v[^1] == v[0] ? v[1..^1] : v;
    }
}
