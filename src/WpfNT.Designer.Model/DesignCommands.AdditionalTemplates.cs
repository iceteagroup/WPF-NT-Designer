// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>
/// Visual Studio's Edit Additional Templates (Phase 16q): the item template, item container style and items panel of an
/// ItemsControl, a TabControl's content template and a headered control's header template, each as a resource of its
/// own (Edit a Copy, Create Empty), written like Edit Template's.
/// </summary>
public sealed partial class DesignCommands
{
    /// <summary>The template properties of Edit Additional Templates, in menu order.</summary>
    public static readonly IReadOnlyList<string> AdditionalTemplateProperties = ["ItemTemplate", "ItemContainerStyle", "ItemsPanel", "ContentTemplate", "HeaderTemplate"];

    /// <summary>
    /// The template properties Edit Additional Templates offers for a type, in menu order: <c>ItemTemplate</c>,
    /// <c>ItemContainerStyle</c> and <c>ItemsPanel</c> for an ItemsControl, <c>ContentTemplate</c> for a TabControl and
    /// <c>HeaderTemplate</c> for a HeaderedContentControl or HeaderedItemsControl.
    /// </summary>
    /// <param name="type">The element's type.</param>
    /// <returns>The properties; empty for other types.</returns>
    public static string[] AdditionalTemplates(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var result = new List<string>();
        if (typeof(ItemsControl).IsAssignableFrom(type))
        {
            result.AddRange(["ItemTemplate", "ItemContainerStyle", "ItemsPanel"]);
        }

        if (typeof(TabControl).IsAssignableFrom(type))
        {
            result.Add("ContentTemplate");
        }

        if (typeof(HeaderedContentControl).IsAssignableFrom(type) || typeof(HeaderedItemsControl).IsAssignableFrom(type))
        {
            result.Add("HeaderTemplate");
        }

        return [.. result];
    }

    /// <summary>
    /// The type an ItemsControl's ItemContainerStyle targets: its <see cref="StyleTypedPropertyAttribute"/>
    /// (<c>ListBoxItem</c> for a ListBox), else <see cref="ContentPresenter"/>, as WPF wraps items of a plain ItemsControl.
    /// </summary>
    /// <param name="type">The ItemsControl's type.</param>
    /// <returns>The container type.</returns>
    public static Type ContainerStyleType(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        for (Type? t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            if (t.GetCustomAttributes<StyleTypedPropertyAttribute>(inherit: false).FirstOrDefault(a => a.Property == "ItemContainerStyle") is { StyleTargetType: { } target })
            {
                return target;
            }
        }

        return typeof(ContentPresenter);
    }

    // Edit Additional Templates > Edit a Copy / Create Empty: a DataTemplate (ItemTemplate, ContentTemplate,
    // HeaderTemplate), an ItemsPanelTemplate or the item container's Style, set on the element with DynamicResource
    // like Edit Template's; an inline value (a property element) is replaced.
    private (CommandResult Result, string? Key, string? Markup) CreateAdditionalResource(int index, string kind, string property, string? key, IReadOnlySet<string>? externalKeys, string? sourceMarkup, int? owner)
    {
        XamlModelItem item = model.ItemAt(index);
        XamlModelItem? holder = ResourceOwner(item, owner);
        if (kind is not ("templateCopy" or "templateEmpty"))
        {
            throw new ArgumentException($"'{kind}' is not a template resource.", nameof(kind));
        }

        if (!AdditionalTemplates(item.ItemType).Contains(property))
        {
            throw new InvalidOperationException($"{item.ItemType.Name} has no {property} to edit.");
        }

        RequireWpfDocument();
        bool copy = kind == "templateCopy";
        bool style = property == "ItemContainerStyle";
        bool panel = property == "ItemsPanel";
        Type container = ContainerStyleType(item.ItemType);
        string defaultKey = style ? container.Name + "Style1" : panel ? "ItemsPanelTemplate1" : "DataTemplate1";
        string resourceKey = Unique(string.IsNullOrWhiteSpace(key) ? defaultKey : key.Trim(), externalKeys);
        string keyAttribute = $" {model.XamlPrefix}:Key=\"{XamlEditor.EscapeAttribute(resourceKey, '"')}\"";
        string targetType = $"{{{model.XamlPrefix}:Type {container.Name}}}";
        XamlElement element = item.Element;
        XamlElement? inline = element.Elements.FirstOrDefault(e => e.IsPropertyElement && e.LocalName == $"{element.LocalName}.{property}");
        string? reference = element.Attribute(property)?.Value;
        XamlElement? written = inline?.Elements.FirstOrDefault(e => !e.IsPropertyElement) ?? KeyedResourceOf(reference);
        IReadOnlyList<string> pieces;
        if (copy && (written is not null || sourceMarkup is not null))
        {
            // A value written in this document (inline, or a keyed resource it refers to), or in App.xaml or a dictionary
            // (its text, given by the server), is copied as written under the new key: XamlWriter would evaluate bindings.
            pieces = [WithKey(sourceMarkup ?? CopyAsWritten(model.Document, written!), keyAttribute)];
        }
        else if (copy && (ResourceKeyOf(reference) is not null || property is "ItemTemplate" or "ContentTemplate" or "HeaderTemplate"))
        {
            // Only text keeps a template's bindings: a template that is not written anywhere the designer reads is not
            // copied from the live object (XamlWriter would write each binding's current value).
            throw new InvalidOperationException(ResourceKeyOf(reference) is { } missing
                ? $"The {property} '{missing}' is not written in this document, App.xaml or its dictionaries, so it cannot be copied without losing its bindings; use Create Empty."
                : $"{item.ItemType.Name} has no {property} to copy written in XAML; use Create Empty.");
        }
        else if (!copy)
        {
            pieces = [style
                ? $"<Style{keyAttribute} TargetType=\"{targetType}\"/>"
                : panel
                    ? $"<ItemsPanelTemplate{keyAttribute}>\n    <StackPanel IsItemsHost=\"True\"/>\n</ItemsPanelTemplate>"
                    : $"<DataTemplate{keyAttribute}>\n    <Grid/>\n</DataTemplate>"];
        }
        else
        {
            var live = item.View?.PlatformObject as FrameworkElement ?? throw new InvalidOperationException($"{item.ItemType.Name} is not on the surface, so it has no {property} to copy.");
            DependencyProperty dp = DependencyPropertyOf(item.ItemType, property);
            object? source = live.GetValue(dp);
            if (source is null && style)
            {
                source = ThemeStyle(live, container);
            }

            if (source is null)
            {
                throw new InvalidOperationException($"{item.ItemType.Name} has no {property} to copy; use Create Empty.");
            }

            var taken = new HashSet<string>(StringComparer.Ordinal) { resourceKey };
            string UniqueKey(string wanted)
            {
                string k = Unique(wanted, externalKeys is null ? taken : new HashSet<string>(externalKeys.Concat(taken), StringComparer.Ordinal));
                taken.Add(k);
                return k;
            }

            string saved = System.Windows.Markup.XamlWriter.Save(source);
            pieces = style ? TidyCopy(saved, resourceKey, targetType, container.Name, UniqueKey) : [TidyTemplateCopy(saved, resourceKey)];
        }

        string markup = string.Join("\n", pieces);
        CommandResult result = Run($"Edit {property} of {item.ItemType.Name}", [item], () =>
        {
            if (inline is not null)
            {
                model.Apply(XamlEditor.RemoveElement(model.Document, model.Document.Elements.First(e => e.Span.Start == inline.Span.Start)));
            }

            if (externalKeys is null)
            {
                foreach (string piece in pieces)
                {
                    model.InsertResource(piece, holder);
                }
            }

            item.Properties[property].SetValue($"{{DynamicResource {resourceKey}}}");
        });
        return (result, resourceKey, externalKeys is null ? null : markup);
    }

    /// <summary>The key of a <c>{StaticResource key}</c> or <c>{DynamicResource key}</c> value, or null.</summary>
    /// <param name="reference">The attribute value.</param>
    /// <returns>The key.</returns>
    public static string? ResourceKeyOf(string? reference) =>
        reference is not null && DataBindings.ParseExtension(reference) is { Name: "StaticResource" or "DynamicResource" } extension
            ? extension.Positional.FirstOrDefault() ?? extension.Named.FirstOrDefault(n => n.Key == "ResourceKey").Value
            : null;

    /// <summary>
    /// The text of a keyed template or style of another file (App.xaml or a resource dictionary; Phase 16q) for Edit a
    /// Copy, without its key and unindented, or a problem: its namespace prefixes (other than the WPF default and
    /// <c>x</c>) must be declared in it or, with the same URIs, on <paramref name="target"/>'s root.
    /// </summary>
    /// <param name="source">The other file.</param>
    /// <param name="key">The resource's key.</param>
    /// <param name="target">The document the copy goes to.</param>
    /// <returns>The markup, or null with a problem (null, null when the file has no such resource).</returns>
    public static (string? Markup, string? Problem) ExternalTemplateMarkup(XamlDocument source, string key, XamlDocument target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        XamlElement? element = source.Elements.LastOrDefault(e => !e.IsPropertyElement && IsTemplateOrStyle(e)
            && e.Attributes.Any(a => a.Name.EndsWith(":Key", StringComparison.Ordinal) && a.Value == key && NamespaceOf(e, a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)]) == XamlLanguage));
        if (element is null)
        {
            return (null, null);
        }

        string text = CopyAsWritten(source, element);
        if (NamespaceOf(element, string.Empty) != Presentation || target.Root.Attribute("xmlns")?.Value != Presentation)
        {
            return (null, $"'{key}' and this document do not both use WPF's namespace as the default, so its copy would not read the same here.");
        }

        foreach (string prefix in Prefixes().Matches(text).Select(m => m.Groups["p"].Value).Distinct(StringComparer.Ordinal))
        {
            if (prefix is "xml" or "xmlns" or "http" or "https" || text.Contains($"xmlns:{prefix}=", StringComparison.Ordinal))
            {
                continue;
            }

            string? uri = NamespaceOf(element, prefix);
            if (uri is null || target.Root.Attribute($"xmlns:{prefix}")?.Value != uri)
            {
                return (null, $"'{key}' uses the prefix '{prefix}', which this document does not declare the same way; declare xmlns:{prefix} first, or copy it by hand.");
            }
        }

        return (text, null);
    }

    private static bool IsTemplateOrStyle(XamlElement e) => e.LocalName is "DataTemplate" or "HierarchicalDataTemplate" or "ItemsPanelTemplate" or "Style";

    private static string? NamespaceOf(XamlElement e, string prefix)
    {
        for (XamlElement? x = e; x is not null; x = x.Parent)
        {
            if (x.Attribute(prefix.Length == 0 ? "xmlns" : $"xmlns:{prefix}") is { } declaration)
            {
                return declaration.Value;
            }
        }

        return null;
    }

    // The document's keyed element a {StaticResource key} or {DynamicResource key} value refers to, or null.
    private XamlElement? KeyedResourceOf(string? reference) =>
        ResourceKeyOf(reference) is not { } key ? null
            : model.Document.Elements.LastOrDefault(e => !e.IsPropertyElement && IsTemplateOrStyle(e)
                && e.Attributes.Any(a => a.Name == $"{model.XamlPrefix}:Key" && a.Value == key));

    // An element's text as written, without the key on its own start tag (keys of resources inside it stay), unindented.
    private static string CopyAsWritten(XamlDocument document, XamlElement element)
    {
        int start = element.Span.Start;
        string text = document.Text[start..element.Span.End];
        if (element.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Key", StringComparison.Ordinal)) is { } own)
        {
            int from = own.LeadingWhitespace.Start - start;
            text = text[..from] + text[(own.Span.End - start)..];
        }

        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        int lineStart = document.Text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        string indent = document.Text[lineStart..start];
        return string.IsNullOrWhiteSpace(indent) && indent.Length > 0
            ? string.Join('\n', text.Split('\n').Select((l, i) => i > 0 && l.StartsWith(indent, StringComparison.Ordinal) ? l[indent.Length..] : l))
            : text;
    }

    // The key goes right after the element's name.
    private static string WithKey(string markup, string keyAttribute) => markup.Insert(markup.IndexOfAny([' ', '/', '>', '\n', '\t'], 1), keyAttribute);

    // Prefixes in element and attribute names and in markup extension values ({x:Type local:Thing}).
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\w.:/])(?<p>[A-Za-z_][\w]*):(?=[A-Za-z_])")]
    private static partial System.Text.RegularExpressions.Regex Prefixes();

    private static DependencyProperty DependencyPropertyOf(Type type, string name)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            if (t.GetField(name + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)?.GetValue(null) is DependencyProperty dp)
            {
                return dp;
            }
        }

        throw new InvalidOperationException($"{type.Name} has no {name} property.");
    }

    // A DataTemplate or ItemsPanelTemplate as XamlWriter saves it, written as Visual Studio writes a copy: the key first,
    // the WPF and XAML namespaces left to the document.
    private static string TidyTemplateCopy(string xaml, string key)
    {
        XElement root = XElement.Parse(xaml);
        foreach (XElement e in root.DescendantsAndSelf().ToArray())
        {
            Simplify(e);
        }

        Clean(root);
        root.ReplaceAttributes(
            root.Attributes().Where(a => a.IsNamespaceDeclaration),
            new XAttribute(XName.Get("Key", XamlLanguage), key),
            root.Attributes().Where(a => !a.IsNamespaceDeclaration).ToList());
        return Write(root);
    }
}
