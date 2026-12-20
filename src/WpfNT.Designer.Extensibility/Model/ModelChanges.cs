// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Extensibility.Model;

/// <summary>
/// What a change of the document did, as <see cref="ModelService.ModelChanged"/> tells it once the outermost editing
/// scope completes: the items added (inserted or pasted), the items removed (with their descendants), and the
/// properties set or cleared on the items that stay. An item moved to another parent is neither added nor removed.
/// </summary>
public sealed class ModelChangedEventArgs : EventArgs
{
    /// <summary>Initializes a new instance of the <see cref="ModelChangedEventArgs"/> class.</summary>
    /// <param name="description">The description of the change (its undo step).</param>
    /// <param name="itemsAdded">The items added.</param>
    /// <param name="itemsRemoved">The items removed.</param>
    /// <param name="propertiesChanged">The properties changed.</param>
    public ModelChangedEventArgs(string description, IEnumerable<ModelItem> itemsAdded, IEnumerable<ModelItem> itemsRemoved, IEnumerable<ModelProperty> propertiesChanged)
    {
        ArgumentNullException.ThrowIfNull(itemsAdded);
        ArgumentNullException.ThrowIfNull(itemsRemoved);
        ArgumentNullException.ThrowIfNull(propertiesChanged);
        Description = description ?? string.Empty;
        ItemsAdded = [.. itemsAdded];
        ItemsRemoved = [.. itemsRemoved];
        PropertiesChanged = [.. propertiesChanged];
    }

    /// <summary>Gets the description of the change (its undo step).</summary>
    public string Description { get; }

    /// <summary>Gets the items added to the document.</summary>
    public IReadOnlyList<ModelItem> ItemsAdded { get; }

    /// <summary>Gets the items removed from the document; they are no longer valid.</summary>
    public IReadOnlyList<ModelItem> ItemsRemoved { get; }

    /// <summary>Gets the properties set or cleared on items that stay in the document.</summary>
    public IReadOnlyList<ModelProperty> PropertiesChanged { get; }
}

/// <summary>Calls the handlers of an event one by one, as <see cref="ContextItemManager"/> calls its subscribers.</summary>
internal static class Callbacks
{
    /// <summary>
    /// Calls each handler. With no <paramref name="failed"/>, an exception goes to the caller; with one, it is told of
    /// a handler that throws (the type that wrote it and the exception), the other handlers are still called, and the
    /// handler is removed when <paramref name="failed"/> answers false.
    /// </summary>
    public static void Raise<THandler>(THandler? handlers, Action<THandler> call, Func<Type, Exception, bool>? failed, Action<THandler> remove)
        where THandler : Delegate
    {
        if (handlers is null)
        {
            return;
        }

        foreach (THandler handler in handlers.GetInvocationList().Cast<THandler>())
        {
            if (failed is null)
            {
                call(handler);
                continue;
            }

            try
            {
                call(handler);
            }
            catch (Exception e)
            {
                if (!failed(OwnerOf(handler), e))
                {
                    remove(handler);
                }
            }
        }
    }

    // The type that wrote the callback: a lambda's closure class is nested in it.
    public static Type OwnerOf(Delegate callback)
    {
        Type? type = callback.Method.DeclaringType;
        while (type is { DeclaringType: { } outer } && type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))
        {
            type = outer;
        }

        return type ?? typeof(Callbacks);
    }
}
