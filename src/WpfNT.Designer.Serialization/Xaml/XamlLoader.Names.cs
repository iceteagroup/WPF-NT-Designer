// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Serialization.Xaml;

public static partial class XamlLoader
{
    private static readonly HashSet<string> TemplateNames = new(StringComparer.Ordinal)
    {
        "ControlTemplate", "DataTemplate", "HierarchicalDataTemplate", "ItemsPanelTemplate",
    };

    /// <summary>
    /// Why an element that did not load has a name another element of its name scope already has: WPF NT's object
    /// writer only says that the name cannot be registered twice in the scope (and until D-604 the loader showed
    /// "Missing CurrentObject before EndObject" instead). The first element with the name loads; this names it and its
    /// line, or returns null when the element's name is its own.
    /// </summary>
    internal static string? DuplicateName(XamlDocument document, XamlElement failed)
    {
        if (NameOf(failed) is not { } name)
        {
            return null;
        }

        XamlElement? scope = Scope(failed);
        XamlElement? first = document.Elements.FirstOrDefault(e =>
            e != failed && e.Span.Start < failed.Span.Start && !e.IsPropertyElement && NameOf(e) == name && Scope(e) == scope);
        if (first is null)
        {
            return null;
        }

        (int line, _) = document.Position(first.Span.Start);
        return $"the name '{name}' is already used by the {first.LocalName} on line {line}; names must be unique in a XAML file (outside templates).";
    }

    private static string? NameOf(XamlElement element) =>
        (element.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Name", StringComparison.Ordinal) && a.Name.Length > 5) ?? element.Attribute("Name"))?.Value is { Length: > 0 } value
            ? value
            : null;

    // The template an element belongs to (templates have name scopes of their own), or null for the document's scope.
    private static XamlElement? Scope(XamlElement element)
    {
        for (XamlElement? at = element.Parent; at is not null; at = at.Parent)
        {
            if (TemplateNames.Contains(at.LocalName))
            {
                return at;
            }
        }

        return null;
    }
}
