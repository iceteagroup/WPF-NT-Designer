// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>
/// Design-time property values (Phase 16p): <c>d:Text="Sample"</c> overrides <c>Text</c> on the surface only, as in
/// Visual Studio 2019 16.7 and later. The Properties window's "Set Design-Time Value" writes one; the real value is
/// left as it is. Writing declares the <c>d</c> and <c>mc</c> namespaces and adds <c>d</c> to <c>mc:Ignorable</c> when
/// missing. Each value is one attribute edit.
/// </summary>
public static class DesignTimeValues
{
    /// <summary>Sets (or with null, removes) the design-time value of a property on elements, in one undo step.</summary>
    /// <param name="model">The document.</param>
    /// <param name="items">The elements.</param>
    /// <param name="property">The property as the Properties window names it (<c>Text</c>, <c>Grid.Row</c>).</param>
    /// <param name="text">The value as attribute text, or null to remove the design-time value.</param>
    public static void Set(XamlModelService model, IReadOnlyList<XamlModelItem> items, string property, string? text)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(property);
        if (!System.Text.RegularExpressions.Regex.IsMatch(property, @"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)?$")
            || property is "DesignWidth" or "DesignHeight" or "DataContext" or "IsHidden" or "IsLocked" or "SnapLines" or "DesignStyle" or "DesignSource")
        {
            throw new ArgumentException($"'{property}' cannot have a design-time value here.", nameof(property));
        }

        model.Change($"{(text is null ? "Clear" : "Set")} design-time {property}", () =>
        {
            foreach (XamlModelItem item in items)
            {
                XamlAttribute? existing = XamlLoader.DesignOverrideAttribute(item.Element, property);
                if (text is null)
                {
                    if (existing is not null)
                    {
                        item.SetAttribute(existing.Name, null);
                    }

                    continue;
                }

                if (existing is not null)
                {
                    item.SetAttribute(existing.Name, text);
                    continue;
                }

                string d = DataBindings.EnsureNamespace(model, DataBindings.DesignNamespace, "d");
                string mc = DataBindings.EnsureNamespace(model, DataBindings.CompatibilityNamespace, "mc");
                XamlElement root = model.Document.Root;
                string ignorable = root.Attribute($"{mc}:Ignorable")?.Value ?? string.Empty;
                if (!ignorable.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(d, StringComparer.Ordinal))
                {
                    model.Apply(XamlEditor.DeclareNamespace(model.Document, model.Document.Root, $"{mc}:Ignorable", ignorable.Length == 0 ? d : $"{ignorable} {d}"));
                }

                item.SetAttribute($"{d}:{property}", text);
            }
        });
    }
}
