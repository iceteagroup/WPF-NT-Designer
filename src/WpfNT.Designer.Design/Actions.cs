// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Design;

/// <summary>Smart-tag layout actions for every element.</summary>
public sealed class LayoutActions : ActionProvider
{
    private static readonly string[] SizeProperties = ["Width", "Height"];
    private static readonly string[] FillProperties = ["Width", "Height", "Margin", "HorizontalAlignment", "VerticalAlignment"];

    /// <inheritdoc/>
    public override IEnumerable<DesignerAction> GetActions(ModelItem item)
    {
        yield return new DesignerActionHeader("Layout");
        yield return new DesignerActionMethod("Reset size", e => Clear(e, SizeProperties)) { Description = "Removes Width and Height, so the element takes its natural size." };
        yield return new DesignerActionMethod("Fill parent", e => Clear(e, FillProperties)) { Description = "Removes size, margin and alignment, so the element stretches over its cell." };
    }

    private static void Clear(ModelItem item, string[] names)
    {
        foreach (string name in names)
        {
            if (item.Properties[name].IsSet)
            {
                item.Properties[name].ClearValue();
            }
        }
    }
}

/// <summary>Smart-tag actions of a StackPanel: its orientation.</summary>
public sealed class StackPanelActions : ActionProvider
{
    /// <inheritdoc/>
    public override IEnumerable<DesignerAction> GetActions(ModelItem item)
    {
        yield return new DesignerActionHeader("Stack panel");
        yield return new DesignerActionProperty("Orientation", PropertyIdentifier.Of("Orientation"));
        yield return new DesignerActionMethod("Arrange horizontally", e => e.Properties["Orientation"].SetValue("Horizontal"));
        yield return new DesignerActionMethod("Arrange vertically", e => e.Properties["Orientation"].ClearValue());
    }
}
