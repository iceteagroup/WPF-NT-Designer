// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using WpfNT.Designer.Extensibility.Model;

namespace WpfNT.Designer.Extensibility.PropertyEditing;

/// <summary>The value of a property as an editor sees it.</summary>
public sealed class PropertyValue
{
    /// <summary>Initializes a new instance of the <see cref="PropertyValue"/> class.</summary>
    /// <param name="property">The property.</param>
    public PropertyValue(ModelProperty property)
    {
        ArgumentNullException.ThrowIfNull(property);
        Property = property;
    }

    /// <summary>Gets the property.</summary>
    public ModelProperty Property { get; }

    /// <summary>Gets or sets the value: the effective value on read; setting writes the source.</summary>
    public object? Value
    {
        get => Property.ComputedValue;
        set => Property.SetValue(value);
    }

    /// <summary>Gets the value as written in the source, or null.</summary>
    public string? StringValue => Property.SourceText;
}

/// <summary>
/// An editor for a property's value. Editors are ordinary WPF NT elements; the designer renders them on the server and
/// streams them to every IDE, so an editor never contains web code.
/// </summary>
public abstract class PropertyValueEditor
{
    /// <summary>Creates the inline editor shown in the property grid row.</summary>
    /// <param name="value">The value to edit.</param>
    /// <returns>The editor.</returns>
    public abstract FrameworkElement CreateInlineEditor(PropertyValue value);
}

/// <summary>An editor with an inline part and an extended part that opens below the row.</summary>
public abstract class ExtendedPropertyValueEditor : PropertyValueEditor
{
    /// <summary>Creates the extended editor.</summary>
    /// <param name="value">The value to edit.</param>
    /// <returns>The editor.</returns>
    public abstract FrameworkElement CreateExtendedEditor(PropertyValue value);
}

/// <summary>An editor that opens in a dialog (for example a collection editor).</summary>
public abstract class DialogPropertyValueEditor : PropertyValueEditor
{
    /// <summary>Gets the dialog title.</summary>
    public virtual string Title => "Edit";

    /// <summary>Gets the dialog's initial size, design units.</summary>
    public virtual Size DialogSize => new(400, 300);

    /// <summary>
    /// Creates the dialog's content. It is shown as an interactive streamed surface; each editing scope it completes
    /// (for example one per button) is one undo step in the document, and the content is created again after each.
    /// </summary>
    /// <param name="value">The value to edit.</param>
    /// <returns>The content.</returns>
    public abstract FrameworkElement CreateDialogContent(PropertyValue value);

    /// <inheritdoc/>
    public override FrameworkElement CreateInlineEditor(PropertyValue value) =>
        new System.Windows.Controls.TextBlock { Text = value?.StringValue ?? string.Empty };
}

/// <summary>An editor for a whole property category (for example a text category with font family, size and style).</summary>
public abstract class CategoryEditor
{
    /// <summary>Gets the category the editor replaces.</summary>
    public abstract string TargetCategory { get; }

    /// <summary>Gets a value indicating whether the editor shows a property, so the grid does not list it again.</summary>
    /// <param name="property">The property.</param>
    /// <returns>True when the editor shows it.</returns>
    public abstract bool ConsumesProperty(PropertyIdentifier property);

    /// <summary>Creates the editor for an item.</summary>
    /// <param name="item">The item.</param>
    /// <returns>The editor.</returns>
    public abstract FrameworkElement CreateEditor(ModelItem item);
}

/// <summary>
/// The types the designer offers for a new object in an editor (Visual Studio's "Add another item" and "Select Object";
/// Phase 16e): the project's own creatable types and the controls of the document's toolbox. The designer publishes it in
/// <see cref="EditingContext.Services"/> before it creates a dialog editor's content.
/// </summary>
public sealed class ItemTypeCatalog
{
    /// <summary>Initializes a new instance of the <see cref="ItemTypeCatalog"/> class.</summary>
    /// <param name="projectTypes">The project's public, creatable types.</param>
    /// <param name="toolboxTypes">The controls of the toolbox, in its order.</param>
    public ItemTypeCatalog(IEnumerable<Type> projectTypes, IEnumerable<Type> toolboxTypes)
    {
        ArgumentNullException.ThrowIfNull(projectTypes);
        ArgumentNullException.ThrowIfNull(toolboxTypes);
        ProjectTypes = [.. projectTypes.Distinct()];
        ToolboxTypes = [.. toolboxTypes.Distinct()];
    }

    /// <summary>Gets the project's public, creatable types (its controls and its data types).</summary>
    public IReadOnlyList<Type> ProjectTypes { get; }

    /// <summary>Gets the controls of the document's toolbox, in its order.</summary>
    public IReadOnlyList<Type> ToolboxTypes { get; }
}
