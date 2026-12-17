// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>
/// Visual Studio's resource commands (Phase 15b): Edit Style and Edit Template (Edit a Copy, Create Empty) and Convert to
/// New Resource. Resources go into the document root's resources; the element refers to a style or template with
/// <c>{DynamicResource key}</c>, as Visual Studio writes, and to a converted value with <c>{StaticResource key}</c>.
/// </summary>
public sealed partial class DesignCommands
{
    private const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string XamlLanguage = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>
    /// Creates a style or template resource for an element and makes it use it: <c>styleCopy</c> (its current style,
    /// the theme's when it has none, flattened), <c>styleEmpty</c>, <c>templateCopy</c> or <c>templateEmpty</c> (an empty
    /// ControlTemplate). As in Visual Studio, Edit Template &gt; Edit a Copy (<c>templateCopy</c>) copies the Control's whole
    /// current style, its Template setter included, as a Style resource (<c>ButtonStyle1</c>) set with Style, so the
    /// template keeps its setters (FocusVisualStyle, brushes, padding). A style with a null key applies to every element
    /// of the type and is not set on the element.
    /// </summary>
    /// <param name="index">The element.</param>
    /// <param name="kind">styleCopy, styleEmpty, templateCopy or templateEmpty.</param>
    /// <param name="key">The key, or null for a generated one (or, with <paramref name="applyToAll"/>, none).</param>
    /// <param name="applyToAll">Whether a style is implicit (no key).</param>
    /// <param name="externalKeys">
    /// For a resource defined in another file (App.xaml or a resource dictionary; Phase 15e), the keys used there: the
    /// markup is returned instead of inserted, and only the reference is written here. Null for this document.
    /// </param>
    /// <param name="templateProperty">
    /// For templateCopy and templateEmpty, the template property of Edit Additional Templates (Phase 16q; see
    /// <see cref="AdditionalTemplates"/>); null for the control's Template.
    /// </param>
    /// <param name="sourceMarkup">
    /// For Edit a Copy of an additional template defined in App.xaml or a dictionary, its text there
    /// (<see cref="ExternalTemplateMarkup"/>; Phase 16q), copied in place of the live value.
    /// </param>
    /// <param name="owner">
    /// The element whose resources get the resource in this document: the element itself or one of its ancestors
    /// (Visual Studio's "Define in: This document" element); null for the root.
    /// </param>
    /// <returns>The result, the key used and, for another file, the resource's markup.</returns>
    public (CommandResult Result, string? Key, string? Markup) CreateStyleResource(int index, string kind, string? key, bool applyToAll, IReadOnlySet<string>? externalKeys = null, string? templateProperty = null, string? sourceMarkup = null, int? owner = null)
    {
        if (templateProperty is not null && templateProperty != "Template")
        {
            return CreateAdditionalResource(index, kind, templateProperty, key, externalKeys, sourceMarkup, owner);
        }

        XamlModelItem item = model.ItemAt(index);
        XamlModelItem? holder = ResourceOwner(item, owner);
        bool template = kind.StartsWith("template", StringComparison.Ordinal);
        bool copy = kind.EndsWith("Copy", StringComparison.Ordinal);
        if (kind is not ("styleCopy" or "styleEmpty" or "templateCopy" or "templateEmpty"))
        {
            throw new ArgumentException($"'{kind}' is not a style or template resource.", nameof(kind));
        }

        if (template && !typeof(Control).IsAssignableFrom(item.ItemType))
        {
            throw new InvalidOperationException($"{item.ItemType.Name} is not a Control, so it has no template.");
        }

        string description = (template ? "Edit template of " : "Edit style of ") + item.ItemType.Name;
        if (kind == "templateCopy")
        {
            // Visual Studio's Edit Template > Edit a Copy: the style copy, which holds the template.
            template = false;
        }

        RequireWpfDocument(prefixed: !copy && externalKeys is null);
        string typeName = item.Element.Name;
        string targetType = $"{{{model.XamlPrefix}:Type {typeName}}}";
        string? resourceKey = applyToAll && !template ? null : Unique(string.IsNullOrWhiteSpace(key) ? item.ItemType.Name + (template ? "Template" : "Style") + "1" : key.Trim(), externalKeys);
        string keyAttribute = resourceKey is null ? string.Empty : $" {model.XamlPrefix}:Key=\"{XamlEditor.EscapeAttribute(resourceKey, '"')}\"";
        string markup;
        IReadOnlyList<string>? pieces = null;
        if (!copy)
        {
            markup = template
                ? $"<{W("ControlTemplate")}{keyAttribute} TargetType=\"{targetType}\">\n    <{W("Grid")}/>\n</{W("ControlTemplate")}>"
                : $"<{W("Style")}{keyAttribute} TargetType=\"{targetType}\"/>";
        }
        else
        {
            var live = item.View?.PlatformObject as FrameworkElement ?? throw new InvalidOperationException($"{item.ItemType.Name} is not on the surface, so it has no style to copy.");
            object? source = template
                ? ((Control)live).Template
                : live.Style ?? ThemeStyle(live, item.ItemType);
            if (source is null)
            {
                throw new InvalidOperationException($"{item.ItemType.Name} has no {(template ? "template" : "style")} to copy.");
            }

            // Keys taken by the brushes and focus visual the copy names, as well as the document's and the target's.
            var taken = new HashSet<string>(StringComparer.Ordinal);
            if (resourceKey is not null)
            {
                taken.Add(resourceKey);
            }

            string UniqueKey(string wanted)
            {
                string k = Unique(wanted, externalKeys is null ? taken : new HashSet<string>(externalKeys.Concat(taken), StringComparer.Ordinal));
                taken.Add(k);
                return k;
            }

            pieces = TidyCopy(System.Windows.Markup.XamlWriter.Save(source), resourceKey, targetType, item.ItemType.Name, UniqueKey);
            markup = string.Join("\n", pieces);
        }

        CommandResult result = Run(description, [item], () =>
        {
            if (externalKeys is null)
            {
                // One element at a time: the brushes and the focus visual first, so the copy's StaticResources find them.
                foreach (string piece in pieces ?? [markup])
                {
                    model.InsertResource(piece, holder);
                }
            }

            if (resourceKey is not null)
            {
                item.Properties[template ? "Template" : "Style"].SetValue($"{{{W("DynamicResource")} {resourceKey}}}");
            }
        });
        return (result, resourceKey, externalKeys is null ? null : markup);
    }

    /// <summary>
    /// Moves a property's local value into a new resource and refers to it with <c>{StaticResource key}</c> (Visual
    /// Studio's Convert to New Resource): an attribute value becomes an element of the property's type (a brush a
    /// SolidColorBrush, numbers and text <c>sys:</c> types), an object written as a property element moves as it is.
    /// </summary>
    /// <param name="index">The element.</param>
    /// <param name="property">The property (the element's own, not attached).</param>
    /// <param name="key">The key, or null for a generated one.</param>
    /// <param name="externalKeys">
    /// For a resource defined in another file, the keys used there (see <see cref="CreateStyleResource"/>); the markup is
    /// returned with <see cref="SystemPrefixMarker"/> in place of the System namespace's prefix.
    /// </param>
    /// <param name="owner">The element whose resources get the resource (see <see cref="CreateStyleResource"/>); null for the root.</param>
    /// <returns>The result, the key used and, for another file, the resource's markup.</returns>
    public (CommandResult Result, string Key, string? Markup) ConvertToResource(int index, string property, string? key, IReadOnlySet<string>? externalKeys = null, int? owner = null)
    {
        XamlModelItem item = model.ItemAt(index);
        XamlModelItem? holder = ResourceOwner(item, owner);
        RequireWpfDocument(prefixed: externalKeys is null);
        System.Reflection.PropertyInfo info = item.ItemType.GetProperty(property)
            ?? throw new ArgumentException($"{item.ItemType.Name} has no property '{property}'.", nameof(property));
        XamlElement element = item.Element;
        XamlAttribute? attribute = element.Attribute(property);
        XamlElement? propertyElement = element.Elements.FirstOrDefault(e => e.IsPropertyElement && e.LocalName == $"{element.LocalName}.{property}");

        string body;
        string typeName;
        if (attribute is not null)
        {
            string text = attribute.Value;
            if (text.TrimStart().StartsWith('{') && !text.TrimStart().StartsWith("{}", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{property} is set by a markup extension ({text}); only a value can become a resource.");
            }

            (typeName, body) = ValueResource(info.PropertyType, text);
        }
        else if (propertyElement?.Elements.Where(e => !e.IsPropertyElement).ToArray() is [XamlElement value])
        {
            typeName = value.LocalName;
            body = Unindented(value);
        }
        else
        {
            throw new InvalidOperationException($"{property} has no local value to convert.");
        }

        string resourceKey = Unique(string.IsNullOrWhiteSpace(key) ? typeName + "1" : key.Trim(), externalKeys);
        string keyAttribute = $" {model.XamlPrefix}:Key=\"{XamlEditor.EscapeAttribute(resourceKey, '"')}\"";
        int nameEnd = body.IndexOfAny([' ', '/', '>', '\n'], 1);
        string markup = body.Insert(nameEnd, keyAttribute);
        CommandResult result = Run($"Convert {property} to a resource", [item], () =>
        {
            if (propertyElement is not null)
            {
                model.Apply(XamlEditor.RemoveElement(model.Document, model.Document.Elements.First(e => e.Span.Start == propertyElement.Span.Start)));
            }

            if (externalKeys is null)
            {
                model.InsertResource(markup.Contains('\u0001', StringComparison.Ordinal) ? markup.Replace(SystemPrefixMarker, model.SystemPrefix(), StringComparison.Ordinal) : markup, holder);
            }

            // An element's attributes are read before its own resources, so an element whose own resources get it (the
            // root by default) refers to them dynamically; resources of the application or a dictionary are there
            // before the document loads.
            bool own = externalKeys is null && (holder is null ? item.Parent is null : holder == item);
            item.Properties[property].SetValue($"{{{W(own ? "DynamicResource" : "StaticResource")} {resourceKey}}}");
        });
        return (result, resourceKey, externalKeys is null ? null : markup);
    }

    // The element whose resources get a new resource: the element itself or one of its ancestors that has resources
    // (a FrameworkElement or FrameworkContentElement), or null for the root.
    private XamlModelItem? ResourceOwner(XamlModelItem item, int? owner)
    {
        if (owner is not int index || index == 0)
        {
            return null;
        }

        XamlModelItem candidate = model.ItemAt(index);
        for (WpfNT.Designer.Extensibility.Model.ModelItem? at = item; at is not null; at = at.Parent)
        {
            if (at == candidate)
            {
                return HasResources(candidate.ItemType)
                    ? candidate
                    : throw new InvalidOperationException($"{candidate.ItemType.Name} has no resources to define a resource in.");
            }
        }

        throw new InvalidOperationException($"A resource for {item.ItemType.Name} can be defined in its own resources or an ancestor's, not in {candidate.ItemType.Name}'s.");
    }

    /// <summary>Whether elements of a type have resources (Resources): FrameworkElement and FrameworkContentElement.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether it has resources.</returns>
    public static bool HasResources(Type type) =>
        typeof(FrameworkElement).IsAssignableFrom(type) || typeof(FrameworkContentElement).IsAssignableFrom(type);

    /// <summary>Stands for the prefix of the CLR System namespace in resource markup for another file (sys:Double).</summary>
    public const string SystemPrefixMarker = "\u0001sys";

    // The resource element for an attribute value of a property type: its element name and markup (without the key).
    private (string TypeName, string Markup) ValueResource(Type type, string text)
    {
        Type t = Nullable.GetUnderlyingType(type) ?? type;
        string escaped = System.Security.SecurityElement.Escape(text) ?? text;
        if (typeof(Brush).IsAssignableFrom(t))
        {
            return ("SolidColorBrush", $"<{W("SolidColorBrush")} Color=\"{XamlEditor.EscapeAttribute(text, '"')}\"/>");
        }

        if (t == typeof(string) || t == typeof(object) || t.IsPrimitive || t == typeof(decimal))
        {
            // \u0001sys stands for the System namespace's prefix, declared when the markup is inserted.
            string name = t == typeof(object) ? "String" : t.Name;
            return (name, $"<\u0001sys:{name}>{escaped}</\u0001sys:{name}>");
        }

        if (t.Namespace?.StartsWith("System.Windows", StringComparison.Ordinal) != true)
        {
            throw new InvalidOperationException($"A {t.Name} value cannot be written as a resource here.");
        }

        return (t.Name, $"<{W(t.Name)}>{escaped}</{W(t.Name)}>");
    }

    // The style found for the element's type (an implicit or theme style), else for the nearest base type that has one.
    private static Style? ThemeStyle(FrameworkElement live, Type type)
    {
        for (Type? t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            if (live.TryFindResource(t) is Style style)
            {
                return style;
            }
        }

        return null;
    }

    // Resources need the WPF and XAML namespaces declared. Those written from scratch (an empty style or template, a
    // value) use the document's prefix for WPF's (Phase 16r); a copy of the live style or template is WPF's own XAML
    // in the default namespace, so it needs WPF's as the default.
    private void RequireWpfDocument(bool prefixed = false)
    {
        if (model.WpfPrefix is null || model.XamlPrefix is null)
        {
            throw new InvalidOperationException("Resources are created in documents that declare the WPF and XAML namespaces.");
        }

        if (!prefixed && !model.WpfIsDefault)
        {
            throw new InvalidOperationException("A copy of a style or template is made in documents whose default namespace is WPF's; Create Empty works with a prefix for WPF's namespace.");
        }
    }

    // A WPF type or markup extension, with the document's prefix for the WPF namespace (Phase 16r): Style or wpf:Style.
    private string W(string local) => model.WpfPrefix is { Length: > 0 } prefix ? $"{prefix}:{local}" : local;

    // A key not used in the document (or the other file the resource goes to) yet: ButtonStyle1, ButtonStyle2, ...
    private string Unique(string key, IReadOnlySet<string>? externalKeys = null)
    {
        HashSet<string> used = model.Keys();
        used.UnionWith(externalKeys ?? new HashSet<string>());
        if (!used.Contains(key))
        {
            return key;
        }

        string stem = key.TrimEnd("0123456789".ToCharArray());
        for (int n = 1; ; n++)
        {
            string candidate = stem + n.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    // An element's text with the indentation of its own line taken off its other lines.
    private string Unindented(XamlElement element)
    {
        string text = model.Document.Text[element.Span.Start..element.Span.End].Replace("\r\n", "\n", StringComparison.Ordinal);
        int lineStart = model.Document.Text.LastIndexOf('\n', Math.Max(0, element.Span.Start - 1)) + 1;
        string indent = model.Document.Text[lineStart..element.Span.Start];
        return string.IsNullOrWhiteSpace(indent) && indent.Length > 0
            ? string.Join('\n', text.Split('\n').Select((l, i) => i > 0 && l.StartsWith(indent, StringComparison.Ordinal) ? l[indent.Length..] : l))
            : text;
    }

    /// <summary>
    /// Turns XamlWriter's output for a style or template into markup as Visual Studio writes it: a BasedOn chain flattened
    /// into one style, empty resources dropped, values written as attributes where they can be, the key first and the
    /// target type as <c>{x:Type}</c>, the WPF and XAML namespaces left to the document.
    /// </summary>
    internal static IReadOnlyList<string> TidyCopy(string xaml, string? key, string targetType, string typeName, Func<string, string> uniqueKey)
    {
        XElement root = XElement.Parse(xaml);
        if (root.Name.LocalName == "Style")
        {
            Flatten(root);
        }

        foreach (XElement e in root.DescendantsAndSelf().ToArray())
        {
            Simplify(e);
        }

        Clean(root);

        foreach (XElement empty in root.Descendants().Where(e => e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)
            && e.Elements().All(d => d.Name.LocalName == "ResourceDictionary" && !d.HasElements && !d.HasAttributes)).ToArray())
        {
            empty.Remove();
        }

        // As Visual Studio's copies: colours become named brushes, the focus visual a style of its own.
        List<XElement> extras = ExtractResources(root, typeName, uniqueKey);

        // Namespaces nothing uses any more (XamlWriter's s: for System values written as attributes now).
        foreach (XAttribute declaration in root.Attributes().Where(a => a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.Xmlns).ToArray())
        {
            string prefix = declaration.Name.LocalName;
            bool used = root.DescendantsAndSelf().Any(e => e.Name.NamespaceName == declaration.Value
                || e.Attributes().Any(a => (!a.IsNamespaceDeclaration && a.Name.NamespaceName == declaration.Value) || a.Value.Contains(prefix + ":", StringComparison.Ordinal)));
            if (!used && declaration.Value != XamlLanguage)
            {
                declaration.Remove();
            }
        }

        var attributes = root.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName != "TargetType").ToList();
        root.ReplaceAttributes(
            root.Attributes().Where(a => a.IsNamespaceDeclaration),
            key is null ? null : new XAttribute(XName.Get("Key", XamlLanguage), key),
            new XAttribute("TargetType", targetType),
            attributes);

        return [.. extras.Append(root).Select(Write)];
    }

    /// <summary>
    /// What XamlWriter writes differently from Visual Studio's copies: <c>Name</c> becomes <c>x:Name</c>, a
    /// TemplateBinding names the property without its owner (<c>{TemplateBinding BorderThickness}</c>), and a uniform
    /// thickness or corner radius is written once (<c>2</c>, not <c>2,2,2,2</c>).
    /// </summary>
    private static void Clean(XElement root)
    {
        foreach (XElement e in root.DescendantsAndSelf())
        {
            XAttribute[] attributes = [.. e.Attributes()];
            if (attributes.Any(a => a.Name == "Name"))
            {
                e.ReplaceAttributes(attributes.Select(a => a.Name == "Name" ? new XAttribute(XName.Get("Name", XamlLanguage), a.Value) : a));
            }

            foreach (XAttribute a in e.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                string value = System.Text.RegularExpressions.Regex.Replace(a.Value, @"\{TemplateBinding\s+\w+\.(\w+)\}", "{TemplateBinding $1}");
                value = System.Text.RegularExpressions.Regex.Replace(value, @"^(-?\d+(?:\.\d+)?),\1,\1,\1$", "$1");
                if (value != a.Value)
                {
                    a.Value = value;
                }
            }
        }
    }

    // One element as markup: indented by four spaces, the WPF and XAML namespaces left to the document (which declares
    // them as its default and as x).
    private static string Write(XElement element)
    {
        // Declared on the element itself, so XmlWriter uses x: (not an invented p1:) and the declaration is removed below.
        if (element.Attribute(XNamespace.Xmlns + "x") is null)
        {
            element.Add(new XAttribute(XNamespace.Xmlns + "x", XamlLanguage));
        }

        var settings = new XmlWriterSettings { Indent = true, IndentChars = "    ", OmitXmlDeclaration = true, NewLineChars = "\n", NewLineHandling = NewLineHandling.Replace };
        var text = new StringBuilder();
        using (var writer = XmlWriter.Create(text, settings))
        {
            element.WriteTo(writer);
        }

        // Empty elements end with "/>", as the designer writes them (XmlWriter writes " />").
        string written = text.ToString()
            .Replace($" xmlns=\"{Presentation}\"", string.Empty, StringComparison.Ordinal)
            .Replace($" xmlns:x=\"{XamlLanguage}\"", string.Empty, StringComparison.Ordinal);
        return System.Text.RegularExpressions.Regex.Replace(written.Replace("\" />", "\"/>", StringComparison.Ordinal), @"(<[\w.:]+) />", "$1/>");
    }

    /// <summary>
    /// Visual Studio's naming in a copy (Phase 15e): each colour of a Background, BorderBrush or Foreground setter becomes
    /// a SolidColorBrush resource named Type.State.Part (Button.Static.Background, Button.MouseOver.Border,
    /// Button.Disabled.Foreground), the state from the trigger the setter is in; the focus visual style becomes the
    /// FocusVisual resource. The setters refer to them with StaticResource. Returns the new resources, in order.
    /// </summary>
    private static List<XElement> ExtractResources(XElement root, string typeName, Func<string, string> uniqueKey)
    {
        XNamespace wpf = Presentation;
        XName key = XName.Get("Key", XamlLanguage);
        var extras = new List<XElement>();
        var brushes = new Dictionary<string, (string Color, string Key)>(StringComparer.Ordinal);
        foreach (XElement setter in root.Descendants().Where(e => e.Name.LocalName == "Setter").ToArray())
        {
            string property = setter.Attribute("Property")?.Value ?? string.Empty;
            string member = property[(property.LastIndexOf('.') + 1)..];
            XElement? valueElement = setter.Elements().FirstOrDefault(e => e.Name.LocalName == "Setter.Value");
            if (member == "FocusVisualStyle" && valueElement?.Elements().FirstOrDefault(e => e.Name.LocalName == "Style") is { } focus)
            {
                var style = new XElement(focus);
                style.Attribute("TargetType")?.Remove();
                string focusKey = uniqueKey("FocusVisual");
                style.ReplaceAttributes(new XAttribute(key, focusKey), style.Attributes());
                extras.Add(style);
                valueElement.Remove();
                setter.SetAttributeValue("Value", $"{{StaticResource {focusKey}}}");
                continue;
            }

            string? part = member switch { "Background" => "Background", "BorderBrush" => "Border", "Foreground" => "Foreground", _ => null };
            string? color = setter.Attribute("Value")?.Value;
            if (part is null || color is null || !color.StartsWith('#'))
            {
                continue;
            }

            string wanted = $"{typeName}.{StateOf(setter)}.{part}";
            if (!brushes.TryGetValue(wanted, out (string Color, string Key) brush) || brush.Color != color)
            {
                brush = (color, uniqueKey(wanted));
                brushes.TryAdd(wanted, brush);
                extras.Add(new XElement(wpf + "SolidColorBrush", new XAttribute(key, brush.Key), new XAttribute("Color", color)));
            }

            setter.SetAttributeValue("Value", $"{{StaticResource {brush.Key}}}");
        }

        return extras;
    }

    // The state a setter applies in: Static outside triggers, else from the trigger (IsMouseOver: MouseOver, IsEnabled
    // False: Disabled, IsPressed: Pressed, ...).
    private static string StateOf(XElement setter)
    {
        XElement? trigger = setter.Parent;
        if (trigger is null || trigger.Name.LocalName != "Trigger")
        {
            return trigger?.Name.LocalName is "MultiTrigger" or "DataTrigger" or "MultiDataTrigger" ? "State" : "Static";
        }

        string property = trigger.Attribute("Property")?.Value ?? string.Empty;
        string member = property[(property.LastIndexOf('.') + 1)..];
        string value = trigger.Attribute("Value")?.Value ?? string.Empty;
        if (member == "IsEnabled" && string.Equals(value, "False", StringComparison.OrdinalIgnoreCase))
        {
            return "Disabled";
        }

        return member.StartsWith("Is", StringComparison.Ordinal) && member.Length > 2 ? member[2..] : member;
    }

    // Style.BasedOn chains (the theme's Button style is based on ButtonBase's) become one style: base setters first,
    // overridden ones dropped, then the style's own; triggers likewise.
    private static void Flatten(XElement style)
    {
        XElement? basedOn = style.Elements().FirstOrDefault(e => e.Name.LocalName == "Style.BasedOn");
        if (basedOn?.Elements().FirstOrDefault(e => e.Name.LocalName == "Style") is not { } baseStyle)
        {
            return;
        }

        Flatten(baseStyle);
        basedOn.Remove();
        static string Id(XElement setter) => $"{setter.Attribute("Property")?.Value}|{setter.Attribute("TargetName")?.Value}";
        HashSet<string> own = [.. style.Elements().Where(e => e.Name.LocalName == "Setter").Select(Id)];
        XElement[] inherited = [.. baseStyle.Elements().Where(e => e.Name.LocalName == "Setter" && !own.Contains(Id(e)))];
        XElement? firstOwn = style.Elements().FirstOrDefault(e => e.Name.LocalName is "Setter" or "Style.Triggers");
        foreach (XElement setter in inherited)
        {
            if (firstOwn is null)
            {
                style.Add(new XElement(setter));
            }
            else
            {
                firstOwn.AddBeforeSelf(new XElement(setter));
            }
        }

        XElement? baseTriggers = baseStyle.Elements().FirstOrDefault(e => e.Name.LocalName == "Style.Triggers");
        if (baseTriggers is not null)
        {
            XElement? triggers = style.Elements().FirstOrDefault(e => e.Name.LocalName == "Style.Triggers");
            if (triggers is null)
            {
                style.Add(new XElement(baseTriggers));
            }
            else
            {
                triggers.AddFirst(baseTriggers.Elements().Select(t => new XElement(t)));
            }
        }
    }

    // <Setter.Value><SolidColorBrush>#FF000000</SolidColorBrush></Setter.Value> becomes Value="#FF000000", and likewise
    // for plain values, enumeration statics and resource references.
    private static void Simplify(XElement element)
    {
        if (element.Parent is not { } owner || !element.Name.LocalName.EndsWith(".Value", StringComparison.Ordinal)
            || element.Elements().ToArray() is not [XElement value] || owner.Attribute("Value") is not null)
        {
            return;
        }

        string? text = value.Name.LocalName switch
        {
            "Static" when value.Name.NamespaceName == XamlLanguage && value.Attribute("Member")?.Value is { } member =>
                member.Contains('.', StringComparison.Ordinal) && char.IsUpper(member[0]) && IsEnumMember(member) ? member[(member.LastIndexOf('.') + 1)..] : $"{{x:Static {member}}}",
            "DynamicResource" or "StaticResource" when value.Attribute("ResourceKey")?.Value is { } key && !value.HasElements =>
                $"{{{value.Name.LocalName} {key}}}",
            _ when !value.HasAttributes && !value.HasElements && value.Value.Length > 0 && value.Name.LocalName != "String" => value.Value,
            _ => null,
        };
        if (text is null)
        {
            return;
        }

        element.Remove();
        owner.SetAttributeValue("Value", text);
    }

    private static bool IsEnumMember(string member)
    {
        string typeName = member[..member.LastIndexOf('.')];
        return typeof(FrameworkElement).Assembly.GetTypes().Concat(typeof(UIElement).Assembly.GetTypes())
            .Any(t => t.IsEnum && t.Name == typeName);
    }
}
