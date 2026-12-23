// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Extensibility.PropertyEditing;
using Path = System.Windows.Shapes.Path;

namespace WpfNT.Designer.Design;

/// <summary>
/// The collection editor of <c>ItemsControl.Items</c>: the items as a list, a box and Add for a new item, and Remove,
/// Up and Down for the selected one. "Add another item" (Phase 16e, as in Visual Studio) is the type list on the right:
/// the container type first, then the project's types, then the toolbox's controls (<see cref="ItemTypeCatalog"/>); Add
/// creates an item of the selected type. Every button is one undo step in the document. Layout (design units):
/// text box 8,8 200x24; Add 216,8 96x24; list 8,40 200x152; Remove 216,40; Up 216,72; Down 216,104 (96x24 each);
/// type list 320,8 192x184.
/// </summary>
public class ItemsCollectionEditor : DialogPropertyValueEditor
{
    /// <inheritdoc/>
    public override string Title => "Items";

    /// <summary>Gets the collection the editor edits.</summary>
    /// <param name="owner">The element.</param>
    /// <returns>The collection.</returns>
    protected virtual ModelItemCollection Collection(ModelItem owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return owner.Content;
    }

    /// <summary>
    /// Gets the types "Add another item" offers, the default first: the container type, then the project's types, then
    /// the toolbox's controls.
    /// </summary>
    /// <param name="owner">The element.</param>
    /// <returns>The types.</returns>
    protected virtual IReadOnlyList<Type> ItemTypes(ModelItem owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ItemTypeCatalog? catalog = owner.Context.Services.GetService<ItemTypeCatalog>();
        return [.. new[] { ItemType(owner.ItemType) }.Concat(catalog?.ProjectTypes ?? []).Concat(catalog?.ToolboxTypes ?? []).Distinct()];
    }

    /// <summary>Gets how the type list shows a type: the project's types with their namespace.</summary>
    /// <param name="owner">The element.</param>
    /// <param name="type">The type.</param>
    /// <returns>The text.</returns>
    protected virtual string TypeLabel(ModelItem owner, Type type)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(type);
        return owner.Context.Services.GetService<ItemTypeCatalog>()?.ProjectTypes.Contains(type) == true ? $"{type.Name} ({type.Namespace})" : type.Name;
    }

    /// <summary>Creates a new entry.</summary>
    /// <param name="owner">The element.</param>
    /// <param name="type">The type selected in the type list.</param>
    /// <param name="text">The text typed for it, or a default.</param>
    /// <returns>The new item.</returns>
    protected virtual ModelItem NewItem(ModelItem owner, Type type, string text)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(type);
        ModelItem item = ModelFactory.CreateItem(owner.Context, type);
        if (TextProperty(type) is { } property)
        {
            item.Properties[property].SetValue(text);
        }

        return item;
    }

    /// <summary>Adds a new entry of a type to the collection (inside the Add button's undo step).</summary>
    /// <param name="owner">The element.</param>
    /// <param name="items">The collection.</param>
    /// <param name="type">The type selected in the type list.</param>
    /// <param name="text">The text typed for it, or a default.</param>
    protected virtual void AddItem(ModelItem owner, ModelItemCollection items, Type type, string text)
    {
        ArgumentNullException.ThrowIfNull(items);
        items.Add(NewItem(owner, type, text));
    }

    /// <inheritdoc/>
    public override Size DialogSize => new(520, 200);

    /// <inheritdoc/>
    public override FrameworkElement CreateDialogContent(PropertyValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ModelItem owner = value.Property.Parent;
        var canvas = new Canvas { Width = 520, Height = 200 };
        var text = new TextBox { Width = 200, Height = 24 };
        var list = new ListBox { Width = 200, Height = 152 };
        var typeList = new ListBox { Width = 192, Height = 184 };
        text.SetResourceReference(FrameworkElement.StyleProperty, "EditorDialogTextBox");
        list.SetResourceReference(FrameworkElement.StyleProperty, "EditorDialogListBox");
        typeList.SetResourceReference(FrameworkElement.StyleProperty, "EditorDialogListBox");
        ModelItemCollection items = Collection(owner);
        foreach (ModelItem item in items)
        {
            list.Items.Add(DescribeItem(item));
        }

        IReadOnlyList<Type> types = ItemTypes(owner);
        foreach (Type type in types)
        {
            typeList.Items.Add(TypeLabel(owner, type));
        }

        typeList.SelectedIndex = types.Count > 0 ? 0 : -1;
        Type? SelectedType() => typeList.SelectedIndex >= 0 && typeList.SelectedIndex < types.Count ? types[typeList.SelectedIndex] : null;

        Button Add(object label, double top, Action click)
        {
            var button = new Button { Content = label, Width = 96, Height = 24 };
            button.SetResourceReference(FrameworkElement.StyleProperty, "EditorDialogButton");
            button.Click += (_, _) => click();
            Place(canvas, button, 216, top);
            return button;
        }

        Place(canvas, text, 8, 8);
        Place(canvas, list, 8, 40);
        Place(canvas, typeList, 320, 8);
        Button add = Add("Add", 8, () =>
        {
            if (SelectedType() is { } type)
            {
                Edit(owner, "Add item", () => AddItem(owner, items, type, text.Text.Length > 0 ? text.Text : $"{DefaultName} {items.Count + 1}"));
            }
        });
        add.SetResourceReference(FrameworkElement.StyleProperty, "EditorDialogPrimaryButton");
        Add("Remove", 40, () => Selected(items, list, item => Edit(owner, "Remove item", () => items.Remove(item))));
        Name(Add(Arrow("M8,13 L8,3 M4,7 L8,3 L12,7"), 72, () => Selected(items, list, item => Move(owner, items, item, -1))), "Move up");
        Name(Add(Arrow("M8,3 L8,13 M4,9 L8,13 L12,9"), 104, () => Selected(items, list, item => Move(owner, items, item, +1))), "Move down");
        AddButtons(owner, items, (label, top, click) => Add(label, top, () => Selected(items, list, item =>
        {
            if (SelectedType() is { } type)
            {
                click(item, type);
            }
        })));
        return canvas;
    }

    /// <summary>
    /// Adds more buttons under Down (the first at 216,136) that act on the selected item with the type selected in the
    /// type list.
    /// </summary>
    /// <param name="owner">The element.</param>
    /// <param name="items">The collection.</param>
    /// <param name="add">Adds a button: its label, its top, and what a click does with the selected item and type.</param>
    protected virtual void AddButtons(ModelItem owner, ModelItemCollection items, Action<string, double, Action<ModelItem, Type>> add)
    {
    }

    // A line arrow in the text colour of the button it is the content of.
    private static Path Arrow(string data)
    {
        var arrow = new Path
        {
            Data = Geometry.Parse(data),
            Width = 16,
            Height = 16,
            StrokeThickness = 1.3,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        arrow.SetBinding(Shape.StrokeProperty, new Binding(nameof(Control.Foreground)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        return arrow;
    }

    // Names a button that shows an icon only: its tooltip, and its name for a screen reader.
    private static void Name(Button button, string name)
    {
        button.ToolTip = name;
        AutomationProperties.SetName(button, name);
    }

    private static void Place(Canvas canvas, UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        canvas.Children.Add(element);
    }

    /// <summary>Gets the name new entries are numbered with.</summary>
    protected virtual string DefaultName => "Item";

    private static void Selected(ModelItemCollection items, ListBox list, Action<ModelItem> action)
    {
        if (list.SelectedIndex >= 0 && list.SelectedIndex < items.Count)
        {
            action(items[list.SelectedIndex]);
        }
    }

    private static void Move(ModelItem owner, ModelItemCollection items, ModelItem item, int delta)
    {
        int index = items.IndexOf(item) + delta;
        if (index >= 0 && index < items.Count)
        {
            Edit(owner, "Move item", () => items.Insert(index, item));
        }
    }

    /// <summary>Runs a change as one undo step of the document.</summary>
    /// <param name="owner">The element.</param>
    /// <param name="description">The undo description.</param>
    /// <param name="change">The change.</param>
    protected static void Edit(ModelItem owner, string description, Action change)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(change);
        using ModelEditingScope scope = owner.BeginEdit(description);
        change();
        scope.Complete();
    }

    /// <summary>Gets how the list shows an entry.</summary>
    /// <param name="item">The entry.</param>
    /// <returns>The text.</returns>
    protected virtual string DescribeItem(ModelItem item) => Describe(item);

    private static string Describe(ModelItem item)
    {
        string? text = item.Properties["Content"].SourceText ?? item.Properties["Header"].SourceText ?? item.Properties["Text"].SourceText;
        return text is null ? item.ItemType.Name : $"{item.ItemType.Name}: {text}";
    }

    // The container type a new item gets: a menu's (or a submenu's, or a context menu's) items are MenuItems, a tree's
    // (or a tree node's) TreeViewItems, a status bar's StatusBarItems.
    internal static Type ItemType(Type owner) =>
        owner.IsAssignableTo(typeof(ToolBar)) ? typeof(Button)
        : owner.IsAssignableTo(typeof(ComboBox)) ? typeof(ComboBoxItem)
        : owner.IsAssignableTo(typeof(ListView)) ? typeof(ListViewItem)
        : owner.IsAssignableTo(typeof(ListBox)) ? typeof(ListBoxItem)
        : owner.IsAssignableTo(typeof(TreeView)) || owner.IsAssignableTo(typeof(TreeViewItem)) ? typeof(TreeViewItem)
        : owner.IsAssignableTo(typeof(System.Windows.Controls.Primitives.MenuBase)) || owner.IsAssignableTo(typeof(MenuItem)) ? typeof(MenuItem)
        : owner.IsAssignableTo(typeof(TabControl)) ? typeof(TabItem)
        : owner.IsAssignableTo(typeof(System.Windows.Controls.Primitives.StatusBar)) ? typeof(System.Windows.Controls.Primitives.StatusBarItem)
        : typeof(ContentControl);

    // Headered items take the text as their Header.
    internal static string HeaderProperty(Type owner) => TextProperty(ItemType(owner)) ?? "Content";

    // The property a new item of a type gets the typed text in: a header, content, or text; none for other types
    // (a project's data type is written without properties).
    internal static string? TextProperty(Type type) =>
        type.IsAssignableTo(typeof(HeaderedItemsControl)) || type.IsAssignableTo(typeof(HeaderedContentControl)) ? "Header"
        : type.IsAssignableTo(typeof(ContentControl)) ? "Content"
        : type.GetProperty("Text", typeof(string)) is { CanWrite: true, SetMethod.IsPublic: true } ? "Text"
        : null;
}

/// <summary>
/// An editor of a collection property written as a property element (<c>&lt;Grid.RowDefinitions&gt;</c>,
/// <c>&lt;TextBlock.Inlines&gt;</c>): its own item types, the typed text in one property of a new entry. Layout as
/// <see cref="ItemsCollectionEditor"/>.
/// </summary>
public abstract class PropertyItemsEditor : ItemsCollectionEditor
{
    /// <summary>Gets the collection property.</summary>
    protected abstract string PropertyName { get; }

    /// <summary>Gets the types of entry, the default first.</summary>
    protected abstract IReadOnlyList<Type> Types { get; }

    /// <summary>Gets the property a new entry of a type gets the typed text in, or null.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The property name, or null.</returns>
    protected abstract string? EntryTextProperty(Type type);

    /// <summary>Gets the text a new entry gets when none is typed, or null for none.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The text, or null.</returns>
    protected virtual string? DefaultText(Type type) => null;

    /// <inheritdoc/>
    public override string Title => PropertyName;

    /// <inheritdoc/>
    protected override ModelItemCollection Collection(ModelItem owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return Items(owner, PropertyName);
    }

    /// <summary>
    /// The collection of a property: the element's content when it is its content property (a TextBlock's Inlines are
    /// written as its content, not as &lt;TextBlock.Inlines&gt;), else the property element's.
    /// </summary>
    /// <param name="owner">The element.</param>
    /// <param name="property">The collection property.</param>
    /// <returns>The collection.</returns>
    internal static ModelItemCollection Items(ModelItem owner, string property) =>
        System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Windows.Markup.ContentPropertyAttribute>(owner.ItemType, inherit: true)?.Name == property
            ? owner.Content
            : owner.Properties[property].Collection;

    /// <inheritdoc/>
    protected override IReadOnlyList<Type> ItemTypes(ModelItem owner) => Types;

    /// <inheritdoc/>
    protected override string TypeLabel(ModelItem owner, Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Name;
    }

    /// <inheritdoc/>
    protected override void AddItem(ModelItem owner, ModelItemCollection items, Type type, string text)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(type);
        ModelItem item = ModelFactory.CreateItem(owner.Context, type);
        // The numbered default ("Item 3") is the base editor's; a typed text, else this editor's default.
        string? value = text.StartsWith(DefaultName + " ", StringComparison.Ordinal) ? DefaultText(type) : text;
        if (EntryTextProperty(type) is { } property && !string.IsNullOrEmpty(value))
        {
            item.Properties[property].SetValue(value);
        }

        items.Add(item);
    }

    /// <inheritdoc/>
    protected override string DescribeItem(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string? text = EntryTextProperty(item.ItemType) is { } property ? item.Properties[property].SourceText : null;
        return text is null ? item.ItemType.Name : $"{item.ItemType.Name}: {text}";
    }
}

/// <summary>A Grid's RowDefinitions or ColumnDefinitions (W5): the typed size (*, Auto, 2*, 100) as Height or Width.</summary>
public abstract class GridDefinitionsEditor : PropertyItemsEditor
{
    private readonly bool rows;

    /// <summary>Initializes a new instance of the <see cref="GridDefinitionsEditor"/> class.</summary>
    /// <param name="rows">Whether it edits the rows (else the columns).</param>
    protected GridDefinitionsEditor(bool rows) => this.rows = rows;

    /// <inheritdoc/>
    protected override string PropertyName => rows ? "RowDefinitions" : "ColumnDefinitions";

    /// <inheritdoc/>
    protected override string DefaultName => rows ? "Row" : "Column";

    /// <inheritdoc/>
    protected override IReadOnlyList<Type> Types => rows ? [typeof(RowDefinition)] : [typeof(ColumnDefinition)];

    /// <inheritdoc/>
    protected override string? EntryTextProperty(Type type) => rows ? "Height" : "Width";

    /// <inheritdoc/>
    protected override string DescribeItem(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return $"{item.ItemType.Name}: {item.Properties[EntryTextProperty(item.ItemType)!].SourceText ?? "*"}";
    }
}

/// <summary>The editor of <c>Grid.RowDefinitions</c>.</summary>
public sealed class RowDefinitionsEditor() : GridDefinitionsEditor(rows: true);

/// <summary>The editor of <c>Grid.ColumnDefinitions</c>.</summary>
public sealed class ColumnDefinitionsEditor() : GridDefinitionsEditor(rows: false);

/// <summary>
/// The Inlines of a TextBlock, Paragraph or Span (W5), as Visual Studio's Inlines editor: Run (the typed text), LineBreak,
/// Bold, Italic, Underline, Hyperlink and Span (the typed text as a Run inside).
/// </summary>
public sealed class InlinesEditor : PropertyItemsEditor
{
    private static readonly Type[] InlineTypes =
    [
        typeof(System.Windows.Documents.Run), typeof(System.Windows.Documents.LineBreak), typeof(System.Windows.Documents.Bold),
        typeof(System.Windows.Documents.Italic), typeof(System.Windows.Documents.Underline), typeof(System.Windows.Documents.Hyperlink),
        typeof(System.Windows.Documents.Span),
    ];

    /// <inheritdoc/>
    protected override string PropertyName => "Inlines";

    /// <inheritdoc/>
    protected override string DefaultName => "Text";

    /// <inheritdoc/>
    protected override IReadOnlyList<Type> Types => InlineTypes;

    /// <inheritdoc/>
    protected override string? EntryTextProperty(Type type) => type == typeof(System.Windows.Documents.Run) ? "Text" : null;

    /// <inheritdoc/>
    protected override string? DefaultText(Type type) => type == typeof(System.Windows.Documents.Run) ? "Text" : null;

    /// <inheritdoc/>
    protected override void AddItem(ModelItem owner, ModelItemCollection items, Type type, string text)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(type);
        if (type == typeof(System.Windows.Documents.Run) || type == typeof(System.Windows.Documents.LineBreak))
        {
            base.AddItem(owner, items, type, text);
            return;
        }

        // A span (Bold, Italic, Underline, Hyperlink, Span) holds its text as a Run.
        ModelItem span = ModelFactory.CreateItem(owner.Context, type);
        items.Add(span);
        ModelItem run = ModelFactory.CreateItem(owner.Context, typeof(System.Windows.Documents.Run));
        run.Properties["Text"].SetValue(text.StartsWith(DefaultName + " ", StringComparison.Ordinal) ? type.Name : text);
        Items(span, "Inlines").Add(run);
    }

    /// <inheritdoc/>
    protected override string DescribeItem(ModelItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string? text = item.Properties["Text"].SourceText;
        if (text is null && item.ItemType != typeof(System.Windows.Documents.Run) && item.ItemType != typeof(System.Windows.Documents.LineBreak))
        {
            text = string.Join(" ", Items(item, "Inlines").Select(i => i.Properties["Text"].SourceText).OfType<string>());
        }

        return string.IsNullOrEmpty(text) ? item.ItemType.Name : $"{item.ItemType.Name}: {text}";
    }
}

/// <summary>A panel's Children (W5): the toolbox's controls, the typed text as a new control's content or text.</summary>
public sealed class ChildrenEditor : ItemsCollectionEditor
{
    /// <inheritdoc/>
    public override string Title => "Children";

    /// <inheritdoc/>
    protected override IReadOnlyList<Type> ItemTypes(ModelItem owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ItemTypeCatalog? catalog = owner.Context.Services.GetService<ItemTypeCatalog>();
        IEnumerable<Type> controls = (catalog?.ToolboxTypes ?? []).Concat(catalog?.ProjectTypes ?? []).Where(t => t.IsAssignableTo(typeof(UIElement)));
        return [.. new[] { typeof(Button) }.Concat(controls).Distinct()];
    }
}

/// <summary>An element's Triggers (W5): EventTriggers, the typed routed event (FrameworkElement.Loaded by default).</summary>
public sealed class TriggersEditor : PropertyItemsEditor
{
    /// <inheritdoc/>
    protected override string PropertyName => "Triggers";

    /// <inheritdoc/>
    protected override string DefaultName => "Trigger";

    /// <inheritdoc/>
    protected override IReadOnlyList<Type> Types => [typeof(System.Windows.EventTrigger)];

    /// <inheritdoc/>
    protected override string? EntryTextProperty(Type type) => "RoutedEvent";

    /// <inheritdoc/>
    protected override string? DefaultText(Type type) => "FrameworkElement.Loaded";
}

/// <summary>
/// The columns editor of a DataGrid (Phase 16e): Visual Studio's column types (text, check box, combo box, hyperlink,
/// template), each written with its own bindings, in <c>&lt;DataGrid.Columns&gt;</c>. "Change type" changes the selected
/// column to the type selected in the type list with a minimal edit (<see cref="ModelItem.ChangeType"/>) that keeps its
/// Header, Width and binding. Layout as <see cref="ItemsCollectionEditor"/>, with Change type at 216,136.
/// </summary>
public sealed class DataGridColumnsEditor : ItemsCollectionEditor
{
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>The column types, in Visual Studio's order (the text column, the default, first).</summary>
    internal static readonly Type[] ColumnTypes =
        [typeof(DataGridTextColumn), typeof(DataGridCheckBoxColumn), typeof(DataGridComboBoxColumn), typeof(DataGridHyperlinkColumn), typeof(DataGridTemplateColumn)];

    /// <inheritdoc/>
    public override string Title => "Columns";

    /// <inheritdoc/>
    protected override string DefaultName => "Column";

    /// <inheritdoc/>
    protected override ModelItemCollection Collection(ModelItem owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return owner.Properties["Columns"].Collection;
    }

    /// <inheritdoc/>
    protected override IReadOnlyList<Type> ItemTypes(ModelItem owner) => ColumnTypes;

    /// <inheritdoc/>
    protected override string TypeLabel(ModelItem owner, Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Name;
    }

    /// <inheritdoc/>
    protected override ModelItem NewItem(ModelItem owner, Type type, string text)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(type);
        ModelItem column = ModelFactory.CreateItem(owner.Context, type);
        column.Properties["Header"].SetValue(text);
        string binding = Binding(text, Qualifier(owner));
        if (type == typeof(DataGridComboBoxColumn))
        {
            column.Properties["SelectedItemBinding"].SetValue(binding);
            if (owner.Root.Properties["xmlns:x"].SourceText == XamlNamespace)
            {
                // A placeholder the author replaces with the choices (a resource or a static list).
                column.Properties["ItemsSource"].SetValue("{x:Null}");
            }
        }
        else if (type != typeof(DataGridTemplateColumn))
        {
            column.Properties["Binding"].SetValue(binding);
            if (type == typeof(DataGridHyperlinkColumn))
            {
                column.Properties["ContentBinding"].SetValue(binding);
            }
        }

        return column;
    }

    /// <inheritdoc/>
    protected override void AddItem(ModelItem owner, ModelItemCollection items, Type type, string text)
    {
        ArgumentNullException.ThrowIfNull(items);
        ModelItem column = NewItem(owner, type, text);
        items.Add(column);
        if (type == typeof(DataGridTemplateColumn))
        {
            AddCellTemplate(column, Binding(text, Qualifier(owner)));
        }
    }

    /// <inheritdoc/>
    protected override void AddButtons(ModelItem owner, ModelItemCollection items, Action<string, double, Action<ModelItem, Type>> add)
    {
        ArgumentNullException.ThrowIfNull(add);
        add("Change type", 136, (column, type) => Edit(owner!, "Change column type", () => ChangeType(column, type)));
    }

    /// <summary>
    /// Changes a column's type, keeping its binding: <c>Binding</c> and a combo box column's <c>SelectedItemBinding</c>
    /// stand for each other, and a template column gets a cell template showing it; a binding written as a property
    /// element is carried as one. <c>ElementStyle</c> and <c>EditingElementStyle</c> go when the new type's cells are
    /// other elements (a TextBlock's style does not fit a CheckBox).
    /// </summary>
    internal static void ChangeType(ModelItem column, Type type)
    {
        if (column.ItemType == type)
        {
            return;
        }

        CarriedBinding? binding = ReadBinding(column, "Binding") ?? ReadBinding(column, "SelectedItemBinding") ?? CellTemplateBinding(column);
        (Type? Element, Type? Editing) before = CellElements(column.ItemType);
        (Type? Element, Type? Editing) after = CellElements(type);
        if (before.Element != after.Element)
        {
            Clear(column, "ElementStyle");
        }

        if (before.Editing != after.Editing)
        {
            Clear(column, "EditingElementStyle");
        }

        column.ChangeType(type);
        if (binding is null)
        {
            return;
        }

        if (type == typeof(DataGridComboBoxColumn))
        {
            if (!IsSet(column, "SelectedItemBinding"))
            {
                WriteBinding(column.Properties["SelectedItemBinding"], binding);
            }
        }
        else if (type == typeof(DataGridTemplateColumn))
        {
            AddCellTemplate(column, binding);
        }
        else if (!IsSet(column, "Binding"))
        {
            WriteBinding(column.Properties["Binding"], binding);
        }
    }

    // A binding to carry to another column type: markup extension text, or a <Binding …/> object element's type and
    // attributes (its own property elements, such as a converter written as an element, are not carried).
    private sealed record CarriedBinding(string? Text, Type? ElementType, (string Name, string Value)[] Attributes);

    // The cells' element and editing element of a column type (what ElementStyle and EditingElementStyle target).
    private static (Type? Element, Type? Editing) CellElements(Type column) =>
        column == typeof(DataGridCheckBoxColumn) ? (typeof(CheckBox), typeof(CheckBox))
        : column == typeof(DataGridComboBoxColumn) ? (typeof(ComboBox), typeof(ComboBox))
        : column == typeof(DataGridTextColumn) || column == typeof(DataGridHyperlinkColumn) ? (typeof(TextBlock), typeof(TextBox))
        : (null, null);

    // A column property may be written as an attribute, as <Column.X> or as <DataGridBoundColumn.X> (its base class).
    private static IEnumerable<ModelProperty> Writings(ModelItem column, string name) =>
        [column.Properties[name], column.Properties.Find(PropertyIdentifier.Attached(typeof(DataGridBoundColumn), name))];

    private static bool IsSet(ModelItem column, string name) =>
        Writings(column, name).Any(p => p.IsSet && (p.Identifier.DeclaringType is null || column.ItemType.IsAssignableTo(p.Identifier.DeclaringType)));

    private static void Clear(ModelItem column, string name)
    {
        foreach (ModelProperty property in Writings(column, name).Where(p => p.IsSet))
        {
            property.ClearValue();
        }
    }

    private static CarriedBinding? ReadBinding(ModelItem column, string name)
    {
        foreach (ModelProperty property in Writings(column, name).Where(p => p.IsSet))
        {
            if (Carry(property) is { } binding)
            {
                return binding;
            }
        }

        return null;
    }

    private static CarriedBinding? Carry(ModelProperty property)
    {
        if (property.SourceText is { } text)
        {
            return new CarriedBinding(text, null, []);
        }

        return property.Collection is [{ } element]
            ? new CarriedBinding(null, element.ItemType, [.. element.Properties.Where(p => p.SourceText is not null).Select(p => (p.Identifier.Name, p.SourceText!))])
            : null;
    }

    private static void WriteBinding(ModelProperty target, CarriedBinding binding)
    {
        if (binding.Text is { } text)
        {
            target.SetValue(text);
            return;
        }

        ModelItem element = ModelFactory.CreateItem(target.Parent.Context, binding.ElementType!);
        foreach ((string name, string value) in binding.Attributes)
        {
            element.Properties[name].SetValue(value);
        }

        target.Collection.Add(element);
    }

    // The binding of a template column's cell template when it is the skeleton's one TextBlock, or null.
    private static CarriedBinding? CellTemplateBinding(ModelItem column)
    {
        if (column.ItemType != typeof(DataGridTemplateColumn)
            || column.Properties["CellTemplate"].Collection is not [{ } template] || template.Content is not [{ } block] || block.ItemType != typeof(TextBlock))
        {
            return null;
        }

        ModelProperty text = block.Properties["Text"];
        return text.SourceText is { } value
            ? BindingMarkup.IsMatch(value) ? new CarriedBinding(value, null, []) : null
            : Carry(text) is { ElementType: { } type } carried && type.IsAssignableTo(typeof(System.Windows.Data.BindingBase)) ? carried : null;
    }

    // <DataGridTemplateColumn.CellTemplate><DataTemplate><TextBlock Text="{Binding …}"/></DataTemplate>…
    private static void AddCellTemplate(ModelItem column, string binding) => AddCellTemplate(column, new CarriedBinding(binding, null, []));

    private static void AddCellTemplate(ModelItem column, CarriedBinding binding)
    {
        ModelItem template = ModelFactory.CreateItem(column.Context, typeof(DataTemplate));
        column.Properties["CellTemplate"].Collection.Add(template);
        ModelItem block = ModelFactory.CreateItem(column.Context, typeof(TextBlock));
        if (binding.Text is { } text)
        {
            block.Properties["Text"].SetValue(text);
        }

        template.Content.Add(block);
        if (binding.Text is null)
        {
            WriteBinding(block.Properties["Text"], binding);
        }
    }

    // A {Binding …} markup extension, also with a prefix for WPF's namespace ({wpf:Binding …}).
    private static readonly System.Text.RegularExpressions.Regex BindingMarkup = new(@"^\s*\{(?:[A-Za-z_][\w.-]*:)?Binding(?=[\s}])", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // How the document writes WPF's markup extensions: "" or its prefix for WPF's namespace and a colon.
    private static string Qualifier(ModelItem owner) => owner.Context.Services.GetService<ModelService>()?.WpfQualifier ?? string.Empty;

    // The binding a new column gets: its header as the path when it makes one (letters, digits and underscores, spaces
    // dropped: "Column 1" binds Column1), or the item itself; with the document's prefix for WPF's namespace.
    internal static string Binding(string header, string qualifier = "")
    {
        string path = new([.. header.Where(c => char.IsLetterOrDigit(c) || c == '_')]);
        return path.Length > 0 && !char.IsDigit(path[0]) ? $"{{{qualifier}Binding {path}}}" : $"{{{qualifier}Binding}}";
    }
}
