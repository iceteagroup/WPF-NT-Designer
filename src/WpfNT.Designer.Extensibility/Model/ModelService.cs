// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;

namespace WpfNT.Designer.Extensibility.Model;

/// <summary>The document's model, published in <see cref="EditingContext.Services"/>.</summary>
public abstract class ModelService
{
    /// <summary>Gets the root item.</summary>
    public abstract ModelItem Root { get; }

    /// <summary>Finds an item by <c>x:Name</c>.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The item, or null.</returns>
    public abstract ModelItem? FromName(string name);

    /// <summary>Creates an item that is not in the document yet; add it to a <see cref="ModelItem.Content"/> collection.</summary>
    /// <param name="itemType">The element type.</param>
    /// <param name="options">Creation options.</param>
    /// <returns>The new item.</returns>
    public abstract ModelItem CreateItem(Type itemType, CreateOptions options);

    /// <summary>
    /// Gets how WPF's names are written in the document: the empty string when WPF's XAML namespace is the default (or
    /// is not declared), else its prefix and a colon (<c>wpf:</c>). Items made with <see cref="CreateItem"/> already
    /// get the prefix; markup a designer writes as text uses it for WPF's markup extensions, which XAML resolves through
    /// the default namespace (<c>{wpf:Binding Name}</c>).
    /// </summary>
    public virtual string WpfQualifier => string.Empty;

    /// <summary>
    /// Raised after an outermost editing scope completed with changes (API 1.1): the items added and removed and the
    /// properties changed. Every change goes through the model, so a designer hears of the user's edits too (a property
    /// set in the grid, an element dragged or deleted). A handler that changes the model makes a change of its own (an
    /// undo step after this one). A handler that throws is reported as a failure of the extension that wrote it, and the
    /// others are still called. The designer loads the document again after each change: subscribe again from the new
    /// <see cref="EditingContext"/> (<see cref="ServiceManager.Subscribe{TService}(Action{TService})"/>).
    /// </summary>
    public event EventHandler<ModelChangedEventArgs>? ModelChanged;

    /// <summary>Raises <see cref="ModelChanged"/>.</summary>
    /// <param name="e">What changed.</param>
    /// <param name="failed">Told of a handler that throws (see <see cref="ContextItemManager.CallbackFailed"/>); null lets the exception through.</param>
    protected void OnModelChanged(ModelChangedEventArgs e, Func<Type, Exception, bool>? failed = null)
        => Callbacks.Raise(ModelChanged, h => h(this, e), failed, h => ModelChanged -= h);
}

/// <summary>Options for <see cref="ModelFactory.CreateItem(EditingContext, Type, CreateOptions)"/>.</summary>
[Flags]
public enum CreateOptions
{
    /// <summary>An empty element.</summary>
    None = 0,

    /// <summary>Run the type's <see cref="Interaction.DefaultInitializer"/> (what a toolbox drop does).</summary>
    InitializeDefaults = 1,
}

/// <summary>Creates model items.</summary>
public static class ModelFactory
{
    /// <summary>Creates an item that is not in the document yet.</summary>
    /// <param name="context">The editing context.</param>
    /// <param name="itemType">The element type.</param>
    /// <param name="options">Creation options.</param>
    /// <returns>The new item.</returns>
    public static ModelItem CreateItem(EditingContext context, Type itemType, CreateOptions options = CreateOptions.None)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Services.GetRequiredService<ModelService>().CreateItem(itemType, options);
    }
}

/// <summary>
/// The live element of a model item as laid out on the design surface. Coordinates are design units relative to the
/// root's top-left corner.
/// </summary>
public abstract class ViewItem
{
    /// <summary>Gets the live object.</summary>
    public abstract object PlatformObject { get; }

    /// <summary>Gets the element's bounds (without its margin).</summary>
    public abstract Rect Bounds { get; }

    /// <summary>Gets the element's margin.</summary>
    public abstract Thickness Margin { get; }

    /// <summary>Gets the area children are laid out in (inside border and padding), or the bounds.</summary>
    public abstract Rect ContentBounds { get; }

    /// <summary>Gets the element's text baseline from its top, or null when it shows no text.</summary>
    public abstract double? Baseline { get; }
}
