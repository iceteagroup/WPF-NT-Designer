// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Xaml;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>A <c>d:</c> property override of an element (Phase 16p) and the edits that put it in the loaded text.</summary>
/// <param name="Element">The element.</param>
/// <param name="Property">The property it sets (as written after the prefix, such as <c>Text</c> or <c>Grid.Row</c>).</param>
/// <param name="Edits">The edits of the loaded text: the attribute renamed to the property, the real attribute removed.</param>
internal sealed record DesignOverride(XamlElement Element, string Property, IReadOnlyList<SourceEdit> Edits);

public static partial class XamlLoader
{
    /// <summary>The markup compatibility namespace (<c>mc:</c>).</summary>
    public const string CompatibilityNamespace = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    // d: attributes the designer reads itself: they are not property overrides.
    private static readonly HashSet<string> DesignerAttributes = new(StringComparer.Ordinal)
    {
        "DesignWidth", "DesignHeight", "DataContext", "DesignSource", "DesignData", "DesignInstance", "IsHidden", "IsLocked", "SnapLines", "DesignStyle",
    };

    /// <summary>
    /// The <c>d:</c> property override of a property on an element (<c>d:Text</c> for <c>Text</c>; Visual Studio 2019
    /// 16.7 and later), or null: an attribute of that name in the design-time namespace, whatever its prefix. The
    /// designer's own attributes (<c>d:DesignWidth</c>, <c>d:IsHidden</c> and so on) are not overrides.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="property">The property, as written without a prefix (<c>Text</c>, <c>Grid.Row</c>).</param>
    /// <returns>The attribute, or null.</returns>
    public static XamlAttribute? DesignOverrideAttribute(XamlElement element, string property)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(property);
        return DesignerAttributes.Contains(property) ? null : DesignFlagAttribute(element, property);
    }

    // Every d: property override of the document whose property WPF NT knows on the element (d:Text on a TextBlock). The
    // loaded text sets the property to the d: value in place of the real one; the source is unchanged. Attributes that
    // are not properties (d:LayoutOverrides, for one) stay ignored, as mc:Ignorable says.
    // A clr-namespace without an assembly names the project's (local, Phase 16g), as in the reader that loads the text.
    internal static IReadOnlyList<DesignOverride> DesignOverrides(XamlDocument document, System.Reflection.Assembly? local = null)
    {
        var result = new List<DesignOverride>();
        XamlSchemaContext? schema = null;
        foreach (XamlElement element in document.Elements)
        {
            if (element.IsPropertyElement)
            {
                continue;
            }

            foreach (XamlAttribute attribute in element.Attributes)
            {
                int colon = attribute.Name.IndexOf(':', StringComparison.Ordinal);
                if (colon <= 0 || attribute.Name.StartsWith("xmlns", StringComparison.Ordinal))
                {
                    continue;
                }

                string prefix = attribute.Name[..colon];
                string property = attribute.Name[(colon + 1)..];
                if (DesignerAttributes.Contains(property) || NamespaceOf(element, prefix) != DesignNamespace || !IsIgnorable(element, prefix))
                {
                    continue;
                }

                // d:ItemsSource="{d:SampleData}" and "{d:DesignInstance …, CreateList=True}" are filled in after the load.
                if (property == "ItemsSource" && (SampleDataPattern().IsMatch(attribute.Value) || DesignInstancePattern().IsMatch(attribute.Value)))
                {
                    continue;
                }

                // Other design-namespace markup extensions mean nothing to WPF NT's reader.
                if (UsesDesignMarkup(element, attribute.Value))
                {
                    continue;
                }

                schema ??= System.Windows.Markup.XamlReader.GetWpfSchemaContext();
                if (!IsProperty(schema, element, property, local))
                {
                    continue;
                }

                var edits = new List<SourceEdit> { new(attribute.NameSpan.Start, attribute.NameSpan.Length, property) };
                if (element.Attribute(property) is { } real)
                {
                    edits.Add(new SourceEdit(real.Span.Start, real.Span.Length, string.Empty));
                }

                result.Add(new DesignOverride(element, property, edits));
            }
        }

        return result;
    }

    // Whether a prefix is ignorable (mc:Ignorable on the element or an ancestor): the reader drops its attributes.
    private static bool IsIgnorable(XamlElement element, string prefix)
    {
        for (XamlElement? e = element; e is not null; e = e.Parent)
        {
            foreach (XamlAttribute a in e.Attributes)
            {
                int colon = a.Name.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0 && a.Name[(colon + 1)..] == "Ignorable" && NamespaceOf(e, a.Name[..colon]) == CompatibilityNamespace
                    && a.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(prefix, StringComparer.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool UsesDesignMarkup(XamlElement element, string value)
    {
        foreach (System.Text.RegularExpressions.Match m in MarkupPrefixPattern().Matches(value))
        {
            if (NamespaceOf(element, m.Groups["prefix"].Value) == DesignNamespace)
            {
                return true;
            }
        }

        return false;
    }

    // Whether WPF NT knows the property on the element: a member of its type, or an attached property (Grid.Row) of a
    // type of the element's default namespace.
    private static bool IsProperty(XamlSchemaContext schema, XamlElement element, string property, System.Reflection.Assembly? local)
    {
        try
        {
            int dot = property.IndexOf('.', StringComparison.Ordinal);
            if (dot < 0)
            {
                return element.NamespaceUri is { } ns
                    && schema.GetXamlType(new System.Xaml.Schema.XamlTypeName(WithLocalAssembly(ns, local), element.LocalName)) is { } type
                    && type.GetMember(property) is { IsUnknown: false, IsEvent: false };
            }

            return NamespaceOf(element, string.Empty) is { } defaultNamespace
                && schema.GetXamlType(new System.Xaml.Schema.XamlTypeName(defaultNamespace, property[..dot])) is { } owner
                && owner.GetAttachableMember(property[(dot + 1)..]) is { IsUnknown: false, IsEvent: false };
        }
        catch (Exception e) when (e is XamlException or InvalidOperationException or ArgumentException or System.IO.IOException or BadImageFormatException or TypeLoadException)
        {
            return false;
        }
    }

    // After the load: the d: values the loaded text cannot carry. d:DesignStyle (a style for the surface only) and
    // d:ItemsSource="{d:SampleData ItemCount=5}" (generated items, as Visual Studio 2019 16.10 and later shows them).
    private static void ApplyDesignTimeValues(Dictionary<object, XamlElement> nodes, List<LoadDiagnostic> diagnostics, Uri? baseUri)
    {
        var done = new HashSet<XamlElement>();
        foreach ((object instance, XamlElement element) in nodes.ToArray())
        {
            if (instance is Window or Page || instance is not FrameworkElement fe || !done.Add(element))
            {
                continue;
            }

            if (DesignFlagAttribute(element, "DesignStyle") is { } style)
            {
                ApplyDesignStyle(fe, element, style, diagnostics);
            }

            if (fe is ItemsControl items && DesignFlagAttribute(element, "ItemsSource") is { } source)
            {
                System.Collections.IEnumerable? sample = SampleDataPattern().Match(source.Value) is { Success: true } match
                    ? SampleData.Create(element, match.Groups["args"].Value)
                    : DesignInstancePattern().IsMatch(source.Value) ? DesignInstance(element, diagnostics, baseUri, "ItemsSource") as System.Collections.IEnumerable : null;
                if (sample is null)
                {
                    if (DesignInstancePattern().IsMatch(source.Value) && !DesignTimeCreatablePattern().IsMatch(source.Value))
                    {
                        // Without IsDesignTimeCreatable the designer creates no instances: say so instead of an empty list.
                        diagnostics.Add(new LoadDiagnostic("The design-time items were not created: d:DesignInstance needs IsDesignTimeCreatable=True to create them.", element, null, null, Code: "design-data"));
                    }

                    continue;
                }

                try
                {
                    items.ItemsSource = sample;
                }
                catch (InvalidOperationException e)
                {
                    // Items written as children: ItemsSource cannot be used as well.
                    diagnostics.Add(new LoadDiagnostic($"The design-time items were not applied: {e.Message}", element, null, null, LoadException.From(e), "design-data"));
                }
            }
        }
    }

    // d:DesignStyle="{StaticResource Key}": the style found from the element (its resources, its ancestors', the
    // application's), applied on the surface only.
    private static void ApplyDesignStyle(FrameworkElement element, XamlElement node, XamlAttribute attribute, List<LoadDiagnostic> diagnostics)
    {
        System.Text.RegularExpressions.Match match = ResourceReferencePattern().Match(attribute.Value);
        if (!match.Success)
        {
            diagnostics.Add(new LoadDiagnostic("d:DesignStyle takes a {StaticResource} or {DynamicResource} reference to a style.", node, null, null, Code: "design-data"));
            return;
        }

        string key = match.Groups["key"].Value;
        if (element.TryFindResource(key) is not Style style)
        {
            diagnostics.Add(new LoadDiagnostic($"The design-time style '{key}' was not found.", node, null, null, Code: "design-data"));
            return;
        }

        try
        {
            element.Style = style;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            diagnostics.Add(new LoadDiagnostic($"The design-time style '{key}' was not applied: {e.Message}", node, null, null, LoadException.From(e), "design-data"));
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*\{\s*[\w.]+:SampleData(?<args>(?:\s[^}]*)?)\}\s*$")]
    private static partial System.Text.RegularExpressions.Regex SampleDataPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"\{\s*(?<prefix>[\w.]+):")]
    private static partial System.Text.RegularExpressions.Regex MarkupPrefixPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*\{\s*(?:StaticResource|DynamicResource)\s+(?:ResourceKey\s*=\s*)?(?<key>[^\s{}]+)\s*\}\s*$")]
    private static partial System.Text.RegularExpressions.Regex ResourceReferencePattern();
}
