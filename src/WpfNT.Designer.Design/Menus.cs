// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows.Controls;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Design;

/// <summary>
/// Visual Studio's Edit Additional Templates submenu (Phase 16q), as a context menu provider (Phase 16r): one
/// submenu per template property of the element, each with Edit Current, Edit a Copy… and Create Empty…. The entries
/// are the designer's own commands (<c>additional:Property:current|copy|empty</c>), which the client runs: they open
/// the resource dialog or the template scope. Disabled when the element has none, or for several elements.
/// </summary>
public sealed class AdditionalTemplatesMenu : ContextMenuProvider
{
    /// <summary>The submenu's title.</summary>
    public const string Title = "Edit Additional Templates";

    /// <summary>Visual Studio's titles of the template properties.</summary>
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["ItemTemplate"] = "Edit Generated Items (ItemTemplate)",
        ["ItemContainerStyle"] = "Edit Generated Item Container (ItemContainerStyle)",
        ["ItemsPanel"] = "Edit Layout of Items (ItemsPanel)",
        ["ContentTemplate"] = "Edit Displayed Content (ContentTemplate)",
        ["HeaderTemplate"] = "Edit Header (HeaderTemplate)",
    };

    /// <summary>
    /// The template properties of a type, in menu order: ItemTemplate, ItemContainerStyle and ItemsPanel for an
    /// ItemsControl, ContentTemplate for a TabControl, HeaderTemplate for a HeaderedContentControl or HeaderedItemsControl.
    /// </summary>
    /// <param name="type">The element's type.</param>
    /// <returns>The properties; empty for other types.</returns>
    public static string[] PropertiesOf(Type type)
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

    /// <inheritdoc/>
    public override IEnumerable<MenuAction> GetItems(IReadOnlyList<ModelItem> selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        string[] properties = selection.Count == 1 ? PropertiesOf(selection[0].ItemType) : [];
        var menu = new MenuAction(Title) { Enabled = properties.Length > 0 };
        foreach (string property in properties)
        {
            var submenu = new MenuAction(Labels[property]);
            submenu.Children.Add(new MenuAction("Edit Current") { DesignerCommand = $"additional:{property}:current" });
            submenu.Children.Add(new MenuAction("Edit a Copy…") { DesignerCommand = $"additional:{property}:copy" });
            submenu.Children.Add(new MenuAction("Create Empty…") { DesignerCommand = $"additional:{property}:empty" });
            menu.Children.Add(submenu);
        }

        yield return menu;
    }
}
