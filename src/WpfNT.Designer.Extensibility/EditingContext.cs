// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Extensibility;

/// <summary>
/// The state of one design session for one document: its services and its context items (selection, tool, view). Every
/// feature provider receives the context of the document it works on.
/// </summary>
public class EditingContext
{
    /// <summary>Initializes a new instance of the <see cref="EditingContext"/> class.</summary>
    public EditingContext()
    {
        Services = new ServiceManager();
        Items = new ContextItemManager();
    }

    /// <summary>Gets the services published for this document (for example <see cref="Model.ModelService"/>).</summary>
    public ServiceManager Services { get; }

    /// <summary>Gets the context items of this document (for example <see cref="Selection"/>).</summary>
    public ContextItemManager Items { get; }
}

/// <summary>Services of an <see cref="EditingContext"/>, keyed by type.</summary>
public sealed class ServiceManager
{
    private readonly Dictionary<Type, object> services = [];
    private readonly Dictionary<Type, List<(Delegate Callback, Action<object> Call)>> subscribers = [];

    /// <summary>Publishes a service; replaces an earlier service of the same type, and calls its subscribers.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="instance">The service.</param>
    public void Publish<TService>(TService instance)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(instance);
        services[typeof(TService)] = instance;
        if (subscribers.TryGetValue(typeof(TService), out List<(Delegate Callback, Action<object> Call)>? list))
        {
            foreach ((Delegate callback, Action<object> call) in list.ToArray())
            {
                Call(list, callback, call, instance);
            }
        }
    }

    /// <summary>
    /// Calls back with a service (API 1.1): at once when it is published, and whenever it is published again. The
    /// designer publishes the <see cref="Model.ModelService"/> of each load of the document.
    /// </summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="callback">The callback.</param>
    public void Subscribe<TService>(Action<TService> callback)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (!subscribers.TryGetValue(typeof(TService), out List<(Delegate Callback, Action<object> Call)>? list))
        {
            subscribers[typeof(TService)] = list = [];
        }

        Action<object> call = service => callback((TService)service);
        list.Add((callback, call));
        if (services.TryGetValue(typeof(TService), out object? current))
        {
            Call(list, callback, call, current);
        }
    }

    /// <summary>Stops calling back a callback given to <see cref="Subscribe{TService}(Action{TService})"/> (API 1.1).</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="callback">The callback.</param>
    public void Unsubscribe<TService>(Action<TService> callback)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (subscribers.TryGetValue(typeof(TService), out List<(Delegate Callback, Action<object> Call)>? list))
        {
            list.RemoveAll(s => s.Callback.Equals(callback));
        }
    }

    /// <summary>
    /// Gets or sets what happens when a subscriber throws (API 1.1), as <see cref="ContextItemManager.CallbackFailed"/>:
    /// the type that declares the callback and the exception; false unsubscribes it. With no handler, the exception goes
    /// to the caller of <see cref="Publish{TService}(TService)"/> or <see cref="Subscribe{TService}(Action{TService})"/>.
    /// </summary>
    public Func<Type, Exception, bool>? CallbackFailed { get; set; }

    private void Call(List<(Delegate Callback, Action<object> Call)> list, Delegate callback, Action<object> call, object service)
    {
        if (CallbackFailed is null)
        {
            call(service);
            return;
        }

        try
        {
            call(service);
        }
        catch (Exception e)
        {
            if (!CallbackFailed(Model.Callbacks.OwnerOf(callback), e))
            {
                list.RemoveAll(s => ReferenceEquals(s.Callback, callback));
            }
        }
    }

    /// <summary>Gets a service, or null when it is not published.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <returns>The service, or null.</returns>
    public TService? GetService<TService>()
        where TService : class => services.TryGetValue(typeof(TService), out object? s) ? (TService)s : null;

    /// <summary>Gets a service that must be published.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <returns>The service.</returns>
    /// <exception cref="InvalidOperationException">The service is not published.</exception>
    public TService GetRequiredService<TService>()
        where TService : class => GetService<TService>() ?? throw new InvalidOperationException($"The service {typeof(TService).Name} is not published.");

    /// <summary>Gets a value indicating whether a service is published.</summary>
    /// <param name="serviceType">The service type.</param>
    /// <returns>True when the service is published.</returns>
    public bool Contains(Type serviceType) => services.ContainsKey(serviceType);
}

/// <summary>A piece of document state kept in <see cref="EditingContext.Items"/>; a new instance replaces the old.</summary>
public abstract class ContextItem
{
    /// <summary>Gets the type the item is stored under.</summary>
    public abstract Type ItemType { get; }
}

/// <summary>Context items of an <see cref="EditingContext"/>, with change notification.</summary>
public sealed class ContextItemManager
{
    private readonly Dictionary<Type, ContextItem> items = [];
    private readonly Dictionary<Type, List<(Delegate Callback, Action<ContextItem> Call)>> subscribers = [];

    /// <summary>Gets the current item of a type; a default instance when none was set.</summary>
    /// <typeparam name="TItem">The item type.</typeparam>
    /// <returns>The item.</returns>
    public TItem GetValue<TItem>()
        where TItem : ContextItem, new() => items.TryGetValue(typeof(TItem), out ContextItem? item) ? (TItem)item : new TItem();

    /// <summary>Sets an item and notifies subscribers.</summary>
    /// <param name="value">The new item.</param>
    public void SetValue(ContextItem value)
    {
        ArgumentNullException.ThrowIfNull(value);
        items[value.ItemType] = value;
        if (subscribers.TryGetValue(value.ItemType, out List<(Delegate Callback, Action<ContextItem> Call)>? list))
        {
            foreach ((Delegate callback, Action<ContextItem> call) in list.ToArray())
            {
                if (CallbackFailed is null)
                {
                    call(value);
                    continue;
                }

                try
                {
                    call(value);
                }
                catch (Exception e)
                {
                    // Subscribers are extension code: one that throws does not keep the others from the change, and
                    // one the handler gives up on (disabled after repeated failures) is not called again.
                    if (!CallbackFailed(OwnerOf(callback), e))
                    {
                        list.RemoveAll(s => ReferenceEquals(s.Callback, callback));
                    }
                }
            }
        }
    }

    // The type that wrote the callback: a lambda's closure class is nested in it.
    private static Type OwnerOf(Delegate callback)
    {
        Type? type = callback.Method.DeclaringType;
        while (type is { DeclaringType: { } outer } && type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false))
        {
            type = outer;
        }

        return type ?? typeof(ContextItemManager);
    }

    /// <summary>
    /// Gets or sets what happens when a subscriber throws: the designer reports it like any failure of extension code,
    /// and the other subscribers still get the change. The arguments are the type that declares the callback and the
    /// exception; the result says whether to keep calling the callback (false unsubscribes it, as the designer does once
    /// it disables the extension). With no handler, the exception goes to the caller of <see cref="SetValue"/>.
    /// </summary>
    public Func<Type, Exception, bool>? CallbackFailed { get; set; }

    /// <summary>Calls back whenever an item of a type changes.</summary>
    /// <typeparam name="TItem">The item type.</typeparam>
    /// <param name="callback">The callback.</param>
    public void Subscribe<TItem>(Action<TItem> callback)
        where TItem : ContextItem
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (!subscribers.TryGetValue(typeof(TItem), out List<(Delegate Callback, Action<ContextItem> Call)>? list))
        {
            subscribers[typeof(TItem)] = list = [];
        }

        list.Add((callback, item => callback((TItem)item)));
    }

    /// <summary>Stops calling back a callback given to <see cref="Subscribe{TItem}(Action{TItem})"/>.</summary>
    /// <typeparam name="TItem">The item type.</typeparam>
    /// <param name="callback">The callback.</param>
    public void Unsubscribe<TItem>(Action<TItem> callback)
        where TItem : ContextItem
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (subscribers.TryGetValue(typeof(TItem), out List<(Delegate Callback, Action<ContextItem> Call)>? list))
        {
            list.RemoveAll(s => s.Callback.Equals(callback));
        }
    }
}

/// <summary>The selected model items; the first is the primary selection.</summary>
public sealed class Selection : ContextItem
{
    /// <summary>Initializes a new instance of the <see cref="Selection"/> class with nothing selected.</summary>
    public Selection()
        : this([])
    {
    }

    /// <summary>Initializes a new instance of the <see cref="Selection"/> class.</summary>
    /// <param name="selectedObjects">The selected items, primary first.</param>
    public Selection(IEnumerable<Model.ModelItem> selectedObjects)
    {
        ArgumentNullException.ThrowIfNull(selectedObjects);
        SelectedObjects = [.. selectedObjects];
    }

    /// <summary>Gets the selected items, primary first.</summary>
    public IReadOnlyList<Model.ModelItem> SelectedObjects { get; }

    /// <summary>Gets the primary selection, or null.</summary>
    public Model.ModelItem? PrimarySelection => SelectedObjects.Count > 0 ? SelectedObjects[0] : null;

    /// <inheritdoc/>
    public override Type ItemType => typeof(Selection);
}

/// <summary>
/// The active tool: selection (the default) or creating a toolbox item. The designer sets it when a toolbox item is
/// picked and when the pointer is back (Phase 16r).
/// </summary>
public sealed class Tool : ContextItem
{
    /// <summary>Gets the toolbox item being created, or null for the selection tool.</summary>
    public string? CreationToolboxItemId { get; init; }

    /// <inheritdoc/>
    public override Type ItemType => typeof(Tool);
}

/// <summary>
/// What the designer shows of the document (Phase 16r): the zoom, the visible area and the template being edited. The
/// designer sets it when one of them changes. (Named so as not to clash with <see cref="Model.ViewItem"/>, an element's view.)
/// </summary>
public sealed class DesignView : ContextItem
{
    /// <summary>Gets the zoom factor (1 is 100%).</summary>
    public double Zoom { get; init; } = 1;

    /// <summary>Gets the visible part of the document, in design units from the root's top left corner; empty when unknown.</summary>
    public System.Windows.Rect VisibleArea { get; init; } = System.Windows.Rect.Empty;

    /// <summary>Gets the control whose template is edited (the template scope), or null for the document.</summary>
    public Model.ModelItem? TemplateScope { get; init; }

    /// <summary>Gets the template property of <see cref="TemplateScope"/>: null for the control's Template, else ItemTemplate, ItemsPanel, ...</summary>
    public string? TemplateProperty { get; init; }

    /// <inheritdoc/>
    public override Type ItemType => typeof(DesignView);
}
