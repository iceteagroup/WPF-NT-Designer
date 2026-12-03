// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.ComponentModel;
using System.Reflection;

namespace WpfNT.Designer.Model;

/// <summary>The event a double-click on an element creates a handler for (Phase 16l).</summary>
public sealed partial class DesignCommands
{
    /// <summary>
    /// The default event of a type, as Visual Studio's double-click on an element uses it: the nearest
    /// <c>[DefaultEvent]</c> on the type or its base types that names one of the type's public events (a name ending in
    /// <c>Event</c> also matches without the suffix: ScrollViewer's <c>ScrollChangedEvent</c> is <c>ScrollChanged</c>).
    /// Attributes naming no event (CheckBox's <c>CheckStateChanged</c>, ItemsControl's <c>OnItemsChanged</c>) are
    /// skipped, so a CheckBox gets ToggleButton's <c>Checked</c>. Without one, the root gets <c>Loaded</c> (as in
    /// Visual Studio) and other elements none, except
    /// the controls that usually have one (a TextBox's <c>TextChanged</c>): a double-click on a Grid or a TextBlock writes nothing.
    /// </summary>
    /// <param name="type">The element's type.</param>
    /// <param name="isRoot">Whether the element is the document's root.</param>
    /// <returns>The event's name, or null.</returns>
    public static string? DefaultEvent(Type type, bool isRoot = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        // Asked for every element at every layout capture: the answer is kept per type.
        return DefaultEvents.GetOrAdd((type, isRoot), static key => FindDefaultEvent(key.Type, key.IsRoot));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type Type, bool IsRoot), string?> DefaultEvents = new();

    private static string? FindDefaultEvent(Type type, bool isRoot)
    {
        for (Type? t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            if (t.GetCustomAttribute<DefaultEventAttribute>(inherit: false)?.Name is not { Length: > 0 } name)
            {
                continue;
            }

            if (type.GetEvent(name) is not null)
            {
                return name;
            }

            if (name.EndsWith("Event", StringComparison.Ordinal) && type.GetEvent(name[..^"Event".Length]) is not null)
            {
                return name[..^"Event".Length];
            }
        }

        // Types whose WPF class names no default event, where one is usual.
        foreach ((Type owner, string name) in DesignerDefaultEvents)
        {
            if (type.IsAssignableTo(owner) && type.GetEvent(name) is not null)
            {
                return name;
            }
        }

        return isRoot && type.GetEvent("Loaded") is not null ? "Loaded" : null;
    }

    private static readonly (Type Owner, string Name)[] DesignerDefaultEvents =
    [
        (typeof(System.Windows.Controls.Primitives.TextBoxBase), "TextChanged"),
        (typeof(System.Windows.Controls.PasswordBox), "PasswordChanged"),
        (typeof(System.Windows.Controls.TreeView), "SelectedItemChanged"),
        (typeof(System.Windows.Controls.Primitives.Selector), "SelectionChanged"),
        (typeof(System.Windows.Controls.Primitives.RangeBase), "ValueChanged"),
        (typeof(System.Windows.Controls.DatePicker), "SelectedDateChanged"),
    ];
}
