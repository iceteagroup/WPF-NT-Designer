// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>
/// The design size of a document (Phase 9e): <c>d:DesignWidth</c> and <c>d:DesignHeight</c> on the root, which size
/// the root on the surface only when it sets no <c>Width</c> or <c>Height</c> of its own (a user control or page sized
/// by its container at run time). Setting them declares the <c>d</c> and <c>mc</c> namespaces when missing.
/// </summary>
public static class DesignSize
{
    /// <summary>Reads the design size and whether the root fixes its own size.</summary>
    /// <param name="model">The document source.</param>
    /// <returns>The design width and height (null when not set), and whether the root sets Width or Height.</returns>
    public static (double? Width, double? Height, bool Fixed) Get(XamlDocument model)
    {
        ArgumentNullException.ThrowIfNull(model);
        XamlElement root = model.Root;
        return (Value(root, "DesignWidth"), Value(root, "DesignHeight"), root.Attribute("Width") is not null || root.Attribute("Height") is not null);
    }

    /// <summary>Sets (or with nulls removes) the design size, in one undo step.</summary>
    /// <param name="model">The document.</param>
    /// <param name="width">The design width, or null to remove it.</param>
    /// <param name="height">The design height, or null to remove it.</param>
    public static void Set(XamlModelService model, double? width, double? height)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (width is <= 0 || height is <= 0)
        {
            throw new ArgumentException("A design size must be positive.");
        }

        model.Change(width is null && height is null ? "Remove design size" : "Set design size", () =>
        {
            XamlModelItem root = model.ItemFor(model.Document.Root);
            if (width is null && height is null)
            {
                foreach (string name in new[] { "DesignWidth", "DesignHeight" })
                {
                    if (DesignAttribute(model.Document.Root, name) is { } existing)
                    {
                        root.SetAttribute(existing.Name, null);
                    }
                }

                return;
            }

            string d = DataBindings.EnsureNamespace(model, DataBindings.DesignNamespace, "d");
            string mc = DataBindings.EnsureNamespace(model, DataBindings.CompatibilityNamespace, "mc");
            string ignorable = model.Document.Root.Attribute($"{mc}:Ignorable")?.Value ?? string.Empty;
            if (!ignorable.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(d, StringComparer.Ordinal))
            {
                model.Apply(XamlEditor.DeclareNamespace(model.Document, model.Document.Root, $"{mc}:Ignorable", ignorable.Length == 0 ? d : $"{ignorable} {d}"));
            }

            foreach ((string name, double? value) in new[] { ("DesignWidth", width), ("DesignHeight", height) })
            {
                string attribute = DesignAttribute(model.Document.Root, name)?.Name ?? $"{d}:{name}";
                root.SetAttribute(attribute, value?.ToString(CultureInfo.InvariantCulture));
            }
        });
    }

    private static double? Value(XamlElement root, string name) =>
        DesignAttribute(root, name) is { } a && double.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

    private static XamlAttribute? DesignAttribute(XamlElement root, string name) =>
        root.Attributes.FirstOrDefault(a =>
        {
            int colon = a.Name.IndexOf(':', StringComparison.Ordinal);
            return colon > 0 && a.Name[(colon + 1)..] == name && !a.Name.StartsWith("xmlns", StringComparison.Ordinal)
                && root.Attribute("xmlns:" + a.Name[..colon])?.Value == DataBindings.DesignNamespace;
        });
}
