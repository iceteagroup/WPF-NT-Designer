// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Extensibility.Model;

/// <summary>
/// One object element of the XAML document. Designers read and change the document only through model items; every
/// change becomes a minimal text edit of the source, and changes inside one <see cref="ModelEditingScope"/> are one
/// undo step. A model item stays valid across edits until its element is removed.
/// </summary>
public abstract class ModelItem : System.ComponentModel.INotifyPropertyChanged
{
    /// <summary>
    /// Raised after an editing scope that set or cleared a property of this item completed (API 1.1), with the property's
    /// name as written in XAML (<see cref="ModelProperty.Name"/>: <c>Width</c>, <c>Grid.Row</c>).
    /// </summary>
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raises <see cref="PropertyChanged"/>.</summary>
    /// <param name="propertyName">The property's name.</param>
    /// <param name="failed">Told of a handler that throws (see <see cref="ContextItemManager.CallbackFailed"/>); null lets the exception through.</param>
    protected void OnPropertyChanged(string propertyName, Func<Type, Exception, bool>? failed = null)
        => Callbacks.Raise(PropertyChanged, h => h(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName)), failed, h => PropertyChanged -= h);

    /// <summary>Gets the CLR type of the element.</summary>
    public abstract Type ItemType { get; }

    /// <summary>Gets the element's <c>x:Name</c> (or <c>Name</c>), or null.</summary>
    public abstract string? Name { get; }

    /// <summary>Gets the parent object element, or null for the root.</summary>
    public abstract ModelItem? Parent { get; }

    /// <summary>Gets the root of the document.</summary>
    public abstract ModelItem Root { get; }

    /// <summary>Gets the element's properties set in the source and the properties of its type.</summary>
    public abstract ModelPropertyCollection Properties { get; }

    /// <summary>
    /// Gets the element's content children (for panels, <c>Children</c>; for content controls, at most one), in order.
    /// </summary>
    public abstract ModelItemCollection Content { get; }

    /// <summary>Gets the live view of the element on the design surface, or null when it has none.</summary>
    public abstract ViewItem? View { get; }

    /// <summary>Gets the editing context of the document.</summary>
    public abstract EditingContext Context { get; }

    /// <summary>Gets a value indicating whether the element is still in the document.</summary>
    public abstract bool IsValid { get; }

    /// <summary>Gets the live object the designer created for the element, or null.</summary>
    /// <returns>The live object.</returns>
    public object? GetCurrentValue() => View?.PlatformObject;

    /// <summary>Starts an editing scope: all changes until <see cref="ModelEditingScope.Complete"/> are one undo step.</summary>
    /// <param name="description">The description shown for the undo step.</param>
    /// <returns>The scope.</returns>
    public abstract ModelEditingScope BeginEdit(string description);

    /// <summary>
    /// Changes the element's type in place (Phase 16e; a DataGrid column from text to check box): the tag is renamed, and
    /// the attributes and property elements the new type does not have are removed. The rest of the element's text
    /// (its other attributes, its content, its formatting) is kept; the change is one undo step. The item stays valid.
    /// </summary>
    /// <param name="itemType">The new type; a type of the same XAML namespace keeps the element's prefix.</param>
    public abstract void ChangeType(Type itemType);

    /// <inheritdoc/>
    public override string ToString() => Name is null ? ItemType.Name : $"{ItemType.Name} {Name}";
}

/// <summary>Identifies a property, including an attached property by its owner type (for example <c>Grid.Row</c>).</summary>
/// <param name="DeclaringType">The type that declares the property, or null for the element's own property.</param>
/// <param name="Name">The property name.</param>
public readonly record struct PropertyIdentifier(Type? DeclaringType, string Name)
{
    /// <summary>Gets a value indicating whether the property is attached (has a declaring type).</summary>
    public bool IsAttached => DeclaringType is not null;

    /// <summary>Creates an identifier for an element's own property.</summary>
    /// <param name="name">The property name.</param>
    /// <returns>The identifier.</returns>
    public static PropertyIdentifier Of(string name) => new(null, name);

    /// <summary>Creates an identifier for an attached property.</summary>
    /// <param name="owner">The owner type, for example <c>Canvas</c>.</param>
    /// <param name="name">The property name, for example <c>Left</c>.</param>
    /// <returns>The identifier.</returns>
    public static PropertyIdentifier Attached(Type owner, string name) => new(owner, name);

    /// <inheritdoc/>
    public override string ToString() => DeclaringType is null ? Name : $"{DeclaringType.Name}.{Name}";
}

/// <summary>A property of a <see cref="ModelItem"/>.</summary>
public abstract class ModelProperty
{
    /// <summary>Gets the property's identifier.</summary>
    public abstract PropertyIdentifier Identifier { get; }

    /// <summary>Gets the property name as written in XAML (for example <c>Width</c> or <c>Grid.Row</c>).</summary>
    public string Name => Identifier.ToString();

    /// <summary>Gets the item the property belongs to.</summary>
    public abstract ModelItem Parent { get; }

    /// <summary>Gets a value indicating whether the property is set in the source.</summary>
    public abstract bool IsSet { get; }

    /// <summary>Gets the value as written in the source (an attribute value or markup extension text), or null.</summary>
    public abstract string? SourceText { get; }

    /// <summary>Gets the effective value on the live object, or null when there is none.</summary>
    public abstract object? ComputedValue { get; }

    /// <summary>
    /// Gets the type of the property's values (the CLR property's type, or an attached property's <c>GetX</c> return
    /// type), or null when the item's type has no such property.
    /// </summary>
    public virtual Type? PropertyType
    {
        get
        {
            const System.Reflection.BindingFlags Instance = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
            const System.Reflection.BindingFlags Static = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.FlattenHierarchy;
            return Identifier.DeclaringType is { } owner
                ? owner.GetMethods(Static).FirstOrDefault(m => m.Name == "Get" + Identifier.Name && m.GetParameters().Length == 1)?.ReturnType
                : Parent.ItemType.GetProperties(Instance).FirstOrDefault(p => p.Name == Identifier.Name && p.GetIndexParameters().Length == 0)?.PropertyType;
        }
    }

    /// <summary>
    /// Gets the value set in the source, or null when the property is not set: for an object written as a property
    /// element, its <see cref="ModelItem"/> (null for a collection property's items, however many); for attribute text,
    /// or the content property written as the element's text, the text converted to <see cref="PropertyType"/> (the
    /// text itself for a string, a markup extension, or text that does not convert).
    /// </summary>
    public virtual object? Value => SourceText;

    /// <summary>
    /// Sets the property in the source. Strings are written as they are; other values are converted with their
    /// type converter in the invariant culture. Null clears the property.
    /// </summary>
    /// <param name="value">The new value.</param>
    public abstract void SetValue(object? value);

    /// <summary>Removes the property from the source.</summary>
    public abstract void ClearValue();

    /// <summary>
    /// Gets the items of a collection property written as a property element (for example
    /// <c>&lt;Grid.RowDefinitions&gt;</c> or <c>&lt;DataGrid.Columns&gt;</c>). The property element is created when the
    /// first item is inserted and removed with the last one.
    /// </summary>
    public abstract ModelItemCollection Collection { get; }
}

/// <summary>The properties of a <see cref="ModelItem"/>, by name.</summary>
public abstract class ModelPropertyCollection : IEnumerable<ModelProperty>
{
    /// <summary>Gets the element's own property with a name (created when not set yet).</summary>
    /// <param name="name">The property name.</param>
    public ModelProperty this[string name] => Find(PropertyIdentifier.Of(name));

    /// <summary>Gets an attached property (created when not set yet).</summary>
    /// <param name="owner">The owner type.</param>
    /// <param name="name">The property name.</param>
    public ModelProperty this[Type owner, string name] => Find(PropertyIdentifier.Attached(owner, name));

    /// <summary>Gets a property by identifier (created when not set yet).</summary>
    /// <param name="identifier">The identifier.</param>
    /// <returns>The property.</returns>
    public abstract ModelProperty Find(PropertyIdentifier identifier);

    /// <summary>Enumerates the properties set in the source.</summary>
    /// <returns>The properties.</returns>
    public abstract IEnumerator<ModelProperty> GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The content children of a <see cref="ModelItem"/>.</summary>
public abstract class ModelItemCollection : IReadOnlyList<ModelItem>
{
    /// <inheritdoc/>
    public abstract int Count { get; }

    /// <inheritdoc/>
    public abstract ModelItem this[int index] { get; }

    /// <summary>Appends a new item created with <see cref="ModelFactory"/>.</summary>
    /// <param name="item">The item.</param>
    public void Add(ModelItem item) => Insert(Count, item);

    /// <summary>
    /// Inserts an item: a new item from <see cref="ModelFactory"/>, or an item of this document, which is moved
    /// (its text moves with it).
    /// </summary>
    /// <param name="index">The position among the content children.</param>
    /// <param name="item">The item.</param>
    public abstract void Insert(int index, ModelItem item);

    /// <summary>Removes an item from the document.</summary>
    /// <param name="item">The item.</param>
    /// <returns>True when the item was a child here.</returns>
    public abstract bool Remove(ModelItem item);

    /// <summary>Gets the position of an item, or -1.</summary>
    /// <param name="item">The item.</param>
    /// <returns>The index.</returns>
    public abstract int IndexOf(ModelItem item);

    /// <inheritdoc/>
    public abstract IEnumerator<ModelItem> GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// A group of changes that is one undo step. Dispose without <see cref="Complete"/> to revert every change made in
/// the scope.
/// </summary>
public abstract class ModelEditingScope : IDisposable
{
    /// <summary>Gets or sets the description of the undo step.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Gets a value indicating whether the scope was completed or reverted.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Keeps the changes as one undo step.</summary>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        IsClosed = true;
        OnComplete();
    }

    /// <summary>Reverts every change made in the scope.</summary>
    public void Revert()
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        IsClosed = true;
        OnRevert();
    }

    /// <summary>Reverts the scope when it was neither completed nor reverted.</summary>
    public void Dispose()
    {
        if (!IsClosed)
        {
            Revert();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>Commits the changes.</summary>
    protected abstract void OnComplete();

    /// <summary>Reverts the changes.</summary>
    protected abstract void OnRevert();
}
