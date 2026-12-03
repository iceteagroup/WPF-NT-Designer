// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// Visual Studio's template editing scope (Phase 15g): finds the ControlTemplate a Control uses in the document's XAML
/// and pairs the template's elements with the parts the template built in the live control, so the designer can select,
/// measure and edit them like the document's own elements.
/// </summary>
internal static partial class TemplateScope
{
    private const string XamlLanguage = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>
    /// Finds the ControlTemplate element a control uses: written inline (<c>&lt;Button.Template&gt;</c>), referred to
    /// with <c>Template="{StaticResource key}"</c> or <c>{DynamicResource key}</c>, or set by its Style (keyed, or
    /// implicit for its type) with a Template setter. Returns null when the template is not in this document.
    /// </summary>
    public static XamlElement? FindTemplate(XamlDocument document, XamlElement control)
    {
        if (control.Elements.FirstOrDefault(e => e.LocalName == $"{control.LocalName}.Template") is { } inline)
        {
            return inline.Elements.FirstOrDefault(IsControlTemplate);
        }

        if (control.Attribute("Template")?.Value is { } reference)
        {
            return Keyed(document, reference, IsControlTemplate);
        }

        XamlElement? style = control.Attribute("Style")?.Value is { } styleReference
            ? Keyed(document, styleReference, e => e.LocalName == "Style")
            : document.Elements.LastOrDefault(e => e.LocalName == "Style" && KeyOf(e) is null && TargetsType(e, control.LocalName) && Precedes(e, control));
        return style is null ? null : TemplateOfStyle(document, style);
    }

    /// <summary>
    /// Pairs the template's elements with the live parts: the template's root with the control's visual child, then
    /// each element's object children with the live element's logical children in order; where the counts differ,
    /// named elements are found by name in the applied template.
    /// </summary>
    /// <param name="template">The ControlTemplate element.</param>
    /// <param name="control">The live control using it.</param>
    /// <param name="isFrameworkElement">Whether an element of the XAML is a FrameworkElement (from the model's types).</param>
    public static Dictionary<int, FrameworkElement> MapParts(XamlElement template, Control control, Func<XamlElement, bool> isFrameworkElement)
    {
        control.ApplyTemplate();
        return VisualTreeHelper.GetChildrenCount(control) == 0 || VisualTreeHelper.GetChild(control, 0) is not FrameworkElement root
            ? []
            : MapParts(template, root, name => control.Template?.FindName(name, control) as FrameworkElement, isFrameworkElement);
    }

    /// <summary>
    /// Pairs a template's elements with the live element its root built (Phase 16q: a DataTemplate's root under its
    /// ContentPresenter, an items panel), as <see cref="MapParts(XamlElement, Control, Func{XamlElement, bool})"/> does.
    /// </summary>
    /// <param name="template">The template element (ControlTemplate, DataTemplate, ItemsPanelTemplate).</param>
    /// <param name="root">The live element the template's root element built.</param>
    /// <param name="findName">Finds a named element of the applied template.</param>
    /// <param name="isFrameworkElement">Whether an element of the XAML is a FrameworkElement.</param>
    public static Dictionary<int, FrameworkElement> MapParts(XamlElement template, FrameworkElement root, Func<string, FrameworkElement?> findName, Func<XamlElement, bool> isFrameworkElement)
    {
        var parts = new Dictionary<int, FrameworkElement>();
        XamlElement? rootElement = template.Elements.FirstOrDefault(e => !e.IsPropertyElement);
        if (rootElement is null)
        {
            return parts;
        }

        void Map(XamlElement element, FrameworkElement live)
        {
            parts[element.Index] = live;
            List<XamlElement> children = [.. element.Elements.Where(e => !e.IsPropertyElement && isFrameworkElement(e))];
            List<FrameworkElement> liveChildren = [.. LogicalTreeHelper.GetChildren(live).OfType<FrameworkElement>()];
            if (children.Count == liveChildren.Count)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    Map(children[i], liveChildren[i]);
                }

                return;
            }

            foreach (XamlElement child in children)
            {
                if (NameOf(child) is { } name && findName(name) is FrameworkElement named)
                {
                    Map(child, named);
                }
            }
        }

        Map(rootElement, root);
        return parts;
    }

    /// <summary>
    /// Finds the template element of one of a control's template properties (Edit Additional Templates; Phase 16q):
    /// written inline (<c>&lt;ListBox.ItemTemplate&gt;</c>) or referred to with a StaticResource or DynamicResource of
    /// this document. Returns null when it is not in this document.
    /// </summary>
    public static XamlElement? FindPropertyTemplate(XamlDocument document, XamlElement control, string property)
    {
        static bool IsTemplate(XamlElement e) => e.LocalName is "DataTemplate" or "HierarchicalDataTemplate" or "ItemsPanelTemplate";
        if (control.Elements.FirstOrDefault(e => e.LocalName == $"{control.LocalName}.{property}") is { } inline)
        {
            return inline.Elements.FirstOrDefault(IsTemplate);
        }

        return control.Attribute(property)?.Value is { } reference ? Keyed(document, reference, IsTemplate) : null;
    }

    /// <summary>The element's position as child numbers from the root, which edits inside a template do not change.</summary>
    public static int[] PathOf(XamlElement element)
    {
        var path = new List<int>();
        for (XamlElement e = element; e.Parent is { } parent; e = parent)
        {
            path.Insert(0, parent.Elements.ToList().IndexOf(e));
        }

        return [.. path];
    }

    /// <summary>The element at a path from <see cref="PathOf"/>, or null when the document no longer has it.</summary>
    public static XamlElement? AtPath(XamlDocument document, int[] path)
    {
        XamlElement e = document.Root;
        foreach (int i in path)
        {
            if (e.Elements.ElementAtOrDefault(i) is not { } child)
            {
                return null;
            }

            e = child;
        }

        return e;
    }

    /// <summary>
    /// The keyed resources of a document that shows no visual (Phase 15h): a resource dictionary's own and merged
    /// entries, or App.xaml's Application.Resources (read from the current text). Implicit styles are keyed
    /// <c>type:FullName</c>.
    /// </summary>
    public static (Dictionary<string, object> Resources, string? Problem) Resources(XamlDocument document, LoadResult load, string? path)
    {
        ResourceDictionary? dictionary = load.RootInstance as ResourceDictionary;
        if (dictionary is null && document.Root.LocalName == "Application")
        {
            if (path is null)
            {
                return ([], "App.xaml needs its file to read its resources.");
            }

            (ResourceDictionary? resources, LoadDiagnostic? problem) = XamlLoader.LoadApplicationResources(document, path);
            if (resources is null)
            {
                return ([], problem?.Message ?? "The application's resources could not be loaded.");
            }

            dictionary = resources;
        }

        if (dictionary is null)
        {
            return ([], "This document has no resources to preview a template from.");
        }

        var all = new Dictionary<string, object>(StringComparer.Ordinal);
        void Add(ResourceDictionary d)
        {
            foreach (ResourceDictionary merged in d.MergedDictionaries)
            {
                Add(merged);
            }

            foreach (object key in d.Keys)
            {
                string name = key is Type type ? "type:" + type.FullName : key.ToString() ?? string.Empty;
                if (d[key] is { } value)
                {
                    all[name] = value;
                }
            }
        }

        Add(dictionary);
        return (all, null);
    }

    /// <summary>
    /// A control that uses a ControlTemplate of the resources (Phase 15h): of the template's target type, with the
    /// template (keyed) or the Style whose Template setter holds it; content controls show their type's name.
    /// </summary>
    public static (Control? Preview, string? Problem) Preview(XamlDocument document, XamlElement template, Dictionary<string, object> resources)
    {
        object? resource = null;
        if (KeyOf(template) is { } key)
        {
            resource = resources.GetValueOrDefault(key);
        }
        else
        {
            XamlElement? style = template.Parent;
            while (style is not null && style.LocalName != "Style")
            {
                style = style.Parent;
            }

            if (style is not null)
            {
                resource = KeyOf(style) is { } styleKey
                    ? resources.GetValueOrDefault(styleKey)
                    : resources.Values.OfType<Style>().FirstOrDefault(s => s.TargetType is { } t && TargetsType(style, t.Name));
            }
        }

        Type? target = resource switch
        {
            ControlTemplate t => t.TargetType,
            Style s => s.TargetType,
            _ => null,
        };
        if (target is null || !typeof(Control).IsAssignableFrom(target) || target.IsAbstract)
        {
            return (null, resource is null
                ? "The template is not a keyed resource or part of a Style of this document."
                : "The template's TargetType is not a Control that can be created.");
        }

        Control control;
        try
        {
            control = (Control)Activator.CreateInstance(target)!;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return (null, $"A {target.Name} could not be created for the preview: {e.InnerException?.Message ?? e.Message}");
        }

        if (resource is Style previewStyle)
        {
            control.Style = previewStyle;
        }
        else
        {
            control.Template = (ControlTemplate)resource!;
        }

        if (control is HeaderedContentControl headered)
        {
            headered.Header = target.Name;
        }

        if (control is ContentControl content && content.Content is null)
        {
            content.Content = target.Name;
        }

        control.MinWidth = 80;
        control.MinHeight = 24;
        control.HorizontalAlignment = HorizontalAlignment.Left;
        control.VerticalAlignment = VerticalAlignment.Top;
        return (control, null);
    }

    /// <summary>
    /// Finds the ControlTemplate element of a key (Phase 15h): a keyed ControlTemplate, or the template in the Template
    /// setter of a keyed Style (following BasedOn).
    /// </summary>
    public static XamlElement? TemplateByKey(XamlDocument document, string key)
    {
        if (document.Elements.FirstOrDefault(e => IsControlTemplate(e) && KeyOf(e) == key) is { } template)
        {
            return template;
        }

        return document.Elements.FirstOrDefault(e => e.LocalName == "Style" && KeyOf(e) == key) is { } style ? TemplateOfStyle(document, style) : null;
    }

    /// <summary>
    /// The key a control's template is found by when it is not in the document (Phase 15h): its Template's resource key,
    /// else its Style's.
    /// </summary>
    public static string? ReferencedKey(XamlElement control)
    {
        foreach (string property in new[] { "Template", "Style" })
        {
            if (control.Attribute(property)?.Value is { } value && ResourceReference().Match(value) is { Success: true } m)
            {
                return m.Groups["key"].Value;
            }
        }

        return null;
    }

    private static XamlElement? TemplateOfStyle(XamlDocument document, XamlElement style)
    {
        foreach (XamlElement setter in style.Elements.Where(e => e.LocalName == "Setter" && e.Attribute("Property")?.Value.Trim() is "Template" or "Control.Template"))
        {
            if (setter.Attribute("Value")?.Value is { } value)
            {
                return Keyed(document, value, IsControlTemplate);
            }

            if (setter.Elements.FirstOrDefault(e => e.LocalName == "Setter.Value")?.Elements.FirstOrDefault(IsControlTemplate) is { } template)
            {
                return template;
            }
        }

        // A style based on another one gets its template from there when it sets none itself.
        return style.Attribute("BasedOn")?.Value is { } basedOn && Keyed(document, basedOn, e => e.LocalName == "Style") is { } baseStyle && baseStyle != style
            ? TemplateOfStyle(document, baseStyle)
            : null;
    }

    private static bool IsControlTemplate(XamlElement e) => e.LocalName == "ControlTemplate";

    private static XamlElement? Keyed(XamlDocument document, string reference, Func<XamlElement, bool> kind) =>
        ResourceReference().Match(reference) is { Success: true } m
            ? document.Elements.FirstOrDefault(e => kind(e) && KeyOf(e) == m.Groups["key"].Value)
            : null;

    private static string? KeyOf(XamlElement e) =>
        e.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Key", StringComparison.Ordinal) && IsXamlLanguage(e, a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)]))?.Value;

    private static string? NameOf(XamlElement e) =>
        e.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Name", StringComparison.Ordinal) && IsXamlLanguage(e, a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)]))?.Value
        ?? e.Attribute("Name")?.Value;

    private static bool IsXamlLanguage(XamlElement e, string prefix)
    {
        for (XamlElement? scope = e; scope is not null; scope = scope.Parent)
        {
            if (scope.Attribute($"xmlns:{prefix}") is { } declaration)
            {
                return declaration.Value == XamlLanguage;
            }
        }

        return false;
    }

    private static bool TargetsType(XamlElement style, string typeName) =>
        style.Attribute("TargetType")?.Value.Trim() is { } target
        && (target == typeName || TypeExtension().Match(target) is { Success: true } m && m.Groups["type"].Value == typeName);

    // An implicit style applies to elements after it in the document (resources of an ancestor or of the root).
    private static bool Precedes(XamlElement style, XamlElement control) => style.Index < control.Index;

    [GeneratedRegex(@"^\{\s*(?:StaticResource|DynamicResource)\s+(?:ResourceKey\s*=\s*)?(?<key>[^\s,}]+)\s*\}$")]
    private static partial Regex ResourceReference();

    [GeneratedRegex(@"^\{\s*\w+:Type\s+(?:TypeName\s*=\s*)?(?:\w+:)?(?<type>[\w.]+)\s*\}$")]
    private static partial Regex TypeExtension();
}
