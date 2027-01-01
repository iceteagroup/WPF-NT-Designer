// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>Writes the user's snap lines (<see cref="DocumentSnapLines"/>) to the document's root.</summary>
public static class SnapLineWriter
{
    /// <summary>Writes the attribute (or with null removes it), declaring the design namespace when missing. One undo step.</summary>
    /// <param name="model">The document.</param>
    /// <param name="text">The attribute's text, as <see cref="DocumentSnapLines.Format"/> gives it, or null.</param>
    public static void Set(XamlModelService model, string? text)
    {
        ArgumentNullException.ThrowIfNull(model);
        model.Change("Set snap lines", () =>
        {
            XamlAttribute? existing = XamlLoader.DesignFlagAttribute(model.Document.Root, DocumentSnapLines.AttributeName);
            if (text is null)
            {
                if (existing is not null)
                {
                    model.ItemFor(model.Document.Root).SetAttribute(existing.Name, null);
                }

                return;
            }

            string name = existing?.Name ?? $"{DataBindings.EnsureDesignPrefix(model)}:{DocumentSnapLines.AttributeName}";
            model.ItemFor(model.Document.Root).SetAttribute(name, text);
        });
    }
}
