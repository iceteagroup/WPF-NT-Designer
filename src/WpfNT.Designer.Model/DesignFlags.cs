// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>
/// The design-time flags of the Document Outline's eye and padlock (Phase 16m): <c>d:IsHidden="True"</c> collapses an
/// element on the surface only, <c>d:IsLocked="True"</c> keeps it from being moved, resized or deleted. Setting a flag
/// declares the <c>d</c> and <c>mc</c> namespaces and adds <c>d</c> to <c>mc:Ignorable</c> when missing; clearing it
/// removes the attribute. Each is one attribute edit; nothing else in the source changes.
/// </summary>
public static class DesignFlags
{
    /// <summary>The flag of the outline's eye.</summary>
    public const string Hidden = "IsHidden";

    /// <summary>The flag of the outline's padlock.</summary>
    public const string Locked = "IsLocked";

    /// <summary>Sets or clears a flag on elements, in one undo step.</summary>
    /// <param name="model">The document.</param>
    /// <param name="items">The elements.</param>
    /// <param name="flag"><see cref="Hidden"/> or <see cref="Locked"/>.</param>
    /// <param name="on">True writes the flag, false removes it.</param>
    public static void Set(XamlModelService model, IReadOnlyList<XamlModelItem> items, string flag, bool on)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(items);
        if (flag is not (Hidden or Locked))
        {
            throw new ArgumentException($"'{flag}' is not a design-time flag ({Hidden} or {Locked}).", nameof(flag));
        }

        model.Change($"{(on ? string.Empty : "Clear ")}{flag}", () =>
        {
            foreach (XamlModelItem item in items)
            {
                XamlAttribute? existing = XamlLoader.DesignFlagAttribute(item.Element, flag);
                if (!on)
                {
                    if (existing is not null)
                    {
                        item.SetAttribute(existing.Name, null);
                    }

                    continue;
                }

                if (existing is not null)
                {
                    // Already set ("true" in any case counts): left as written. Otherwise ("False") it becomes True.
                    if (!(bool.TryParse(existing.Value.Trim(), out bool set) && set))
                    {
                        item.SetAttribute(existing.Name, "True");
                    }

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

                item.SetAttribute($"{d}:{flag}", "True");
            }
        });
    }
}
