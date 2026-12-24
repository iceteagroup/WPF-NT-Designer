// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Metadata;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>A row of the property grid.</summary>
/// <param name="Name">The name as written in XAML (<c>Width</c>, <c>Grid.Row</c>).</param>
/// <param name="Category">The category.</param>
/// <param name="Type">The value type's name.</param>
/// <param name="DisplayValue">The value as text (the source text when set, else the effective value), or null when the components differ.</param>
/// <param name="IsReadOnly">Whether it cannot be set.</param>
/// <param name="ValueSource">default, local, style, inherited or expression.</param>
/// <param name="HasEditor">Whether a property value editor is registered.</param>
/// <param name="StandardValues">Allowed values (enumerations, booleans), or null.</param>
/// <param name="IsBindable">Whether a data binding can be set (a writable dependency property).</param>
/// <param name="Markup">The object markup when the value is written as a property element (a gradient brush), else null.</param>
/// <param name="ObjectIndex">The element index of the object the value is written as (a property element's one object element), or -1.</param>
/// <param name="ObjectType">That object's type name, or null.</param>
/// <param name="CanCreate">Whether "New" can create an object for the value (Phase 16n).</param>
/// <param name="IsSet">Whether the source sets the property (on at least one component of a multi-selection).</param>
/// <param name="ExtendedEditor">Whether the registered editor is an <see cref="Extensibility.PropertyEditing.ExtendedPropertyValueEditor"/> (Phase 16d).</param>
public sealed record PropertyRow(string Name, string Category, string Type, string? DisplayValue, bool IsReadOnly, string ValueSource, bool HasEditor, string[]? StandardValues, bool IsBindable = false, string? Markup = null, int ObjectIndex = -1, string? ObjectType = null, bool CanCreate = false, bool IsSet = false, bool ExtendedEditor = false);

/// <summary>A category editor of a component (Phase 16d): its id (the editor's type), category, title and the properties it takes over.</summary>
/// <param name="Id">The editor's id: its type's full name.</param>
/// <param name="Category">The category it edits.</param>
/// <param name="Title">The title shown above it (the category).</param>
/// <param name="Properties">The listed properties of that category it takes over.</param>
public sealed record CategoryEditorRow(string Id, string Category, string Title, string[] Properties);

/// <summary>An event of the property grid's events tab.</summary>
/// <param name="Name">The event name.</param>
/// <param name="Category">The category.</param>
/// <param name="Handler">The wired handler, or null (or when the components differ).</param>
public sealed record EventRow(string Name, string Category, string? Handler);

/// <summary>
/// The property grid's data: the settable properties of the selected components (as the live objects have them),
/// the attached layout properties their parent's placement adapter owns, where each value comes from, and setting or
/// resetting values through the model (an attribute is written or removed).
/// </summary>
public static class PropertyGrid
{
    private static readonly string[] LayoutNames =
    [
        "Width", "Height", "MinWidth", "MinHeight", "MaxWidth", "MaxHeight", "Margin", "Padding", "HorizontalAlignment",
        "VerticalAlignment", "HorizontalContentAlignment", "VerticalContentAlignment", "Orientation", "FlowDirection",
    ];

    private static readonly string[] CommonNames = ["Name", "Content", "Header", "Text", "IsEnabled", "Visibility", "Opacity", "ToolTip", "Tag", "Cursor", "TabIndex", "IsTabStop", "Source", "Command"];

    // Settable properties Visual Studio does not list: the size of the last render pass.
    private static readonly string[] HiddenNames = ["RenderSize"];

    private static readonly string[] TransformNames = ["RenderTransform", "LayoutTransform", "RenderTransformOrigin"];

    // The attached properties Visual Studio lists on every element (Phase 16n), beside the parent panel's: the
    // owner, the property and the category. ToolTip and ContextMenu themselves are the element's own ToolTip and
    // ContextMenu rows (the same dependency properties), and KeyboardNavigation.IsTabStop is left to an element that
    // has its own IsTabStop.
    private static readonly (Type Owner, string Name, string Category)[] Everywhere =
    [
        (typeof(System.Windows.Automation.AutomationProperties), "Name", "Accessibility"),
        (typeof(System.Windows.Automation.AutomationProperties), "HelpText", "Accessibility"),
        (typeof(System.Windows.Automation.AutomationProperties), "AutomationId", "Accessibility"),
        (typeof(System.Windows.Controls.ToolTipService), "ShowDuration", "Miscellaneous"),
        (typeof(System.Windows.Controls.ToolTipService), "InitialShowDelay", "Miscellaneous"),
        (typeof(System.Windows.Controls.ToolTipService), "BetweenShowDelay", "Miscellaneous"),
        (typeof(System.Windows.Controls.ToolTipService), "Placement", "Miscellaneous"),
        (typeof(System.Windows.Controls.ToolTipService), "ShowOnDisabled", "Miscellaneous"),
        (typeof(System.Windows.Controls.ToolTipService), "IsEnabled", "Miscellaneous"),
        (typeof(System.Windows.Controls.ContextMenuService), "Placement", "Miscellaneous"),
        (typeof(System.Windows.Controls.ContextMenuService), "ShowOnDisabled", "Miscellaneous"),
        (typeof(System.Windows.Controls.ContextMenuService), "IsEnabled", "Miscellaneous"),
        (typeof(System.Windows.Controls.ContextMenuService), "HasDropShadow", "Miscellaneous"),
        (typeof(System.Windows.Input.KeyboardNavigation), "TabNavigation", "Miscellaneous"),
        (typeof(System.Windows.Input.KeyboardNavigation), "DirectionalNavigation", "Miscellaneous"),
        (typeof(System.Windows.Input.KeyboardNavigation), "IsTabStop", "Miscellaneous"),
    ];

    // ScrollViewer's attached properties, listed for elements whose template has a ScrollViewer (ListBox, TextBox, …).
    private static readonly string[] ScrollViewerNames = ["HorizontalScrollBarVisibility", "VerticalScrollBarVisibility", "CanContentScroll", "IsDeferredScrollingEnabled", "PanningMode"];

    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Lists the properties and events shared by components.</summary>
    /// <param name="items">The components.</param>
    /// <param name="features">The features (editors, placement adapters).</param>
    /// <param name="withEvents">Whether to list events (documents with a code-behind).</param>
    /// <returns>The rows, sorted by category and name.</returns>
    public static (PropertyRow[] Properties, EventRow[] Events) List(IReadOnlyList<XamlModelItem> items, FeatureHost features, bool withEvents)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(features);
        if (items.Count == 0)
        {
            return ([], []);
        }

        List<PropertyRow>[] perItem = [.. items.Select(i => InheritedRows(i, Rows(i, features)).ToList())];
        var shared = new List<PropertyRow>();
        foreach (PropertyRow row in perItem[0])
        {
            PropertyRow?[] others = [.. perItem.Skip(1).Select(list => list.FirstOrDefault(r => r.Name == row.Name))];
            if (others.Any(o => o is null))
            {
                continue;
            }

            bool same = others.All(o => o!.DisplayValue == row.DisplayValue);
            shared.Add(row with
            {
                DisplayValue = same ? row.DisplayValue : null,
                ValueSource = others.All(o => o!.ValueSource == row.ValueSource) ? row.ValueSource : "default",
                HasEditor = items.Count == 1 && row.HasEditor,
                ExtendedEditor = items.Count == 1 && row.ExtendedEditor,
                ObjectIndex = items.Count == 1 ? row.ObjectIndex : -1,
                ObjectType = others.All(o => o!.ObjectType == row.ObjectType) ? row.ObjectType : null,
                IsSet = row.IsSet || others.Any(o => o!.IsSet),
            });
        }

        EventRow[] events = [];
        if (withEvents)
        {
            List<EventRow>[] perItemEvents = [.. items.Select(i => Events(i).ToList())];
            events = [.. perItemEvents[0]
                .Where(e => perItemEvents.Skip(1).All(list => list.Any(o => o.Name == e.Name)))
                .Select(e => e with { Handler = perItemEvents.Skip(1).All(list => list.First(o => o.Name == e.Name).Handler == e.Handler) ? e.Handler : null })
                .OrderBy(e => e.Name, StringComparer.Ordinal)];
        }

        return ([.. shared.OrderBy(r => CategoryOrder(r.Category)).ThenBy(r => r.Name, StringComparer.Ordinal)], events);
    }

    /// <summary>Sets (or with null text, resets) a property on components; refuses text the type cannot convert.</summary>
    /// <param name="items">The components.</param>
    /// <param name="features">The features (to resolve attached layout properties).</param>
    /// <param name="name">The property name as listed.</param>
    /// <param name="text">The new value as text, or null to reset.</param>
    /// <param name="markup">When true, <paramref name="text"/> is object markup written as a property element.</param>
    public static void Set(IReadOnlyList<XamlModelItem> items, FeatureHost features, string name, string? text, bool markup)
    {
        if (!markup)
        {
            Set(items, features, name, text);
            return;
        }

        ArgumentNullException.ThrowIfNull(items);
        foreach (XamlModelItem item in items)
        {
            (PropertyIdentifier id, Type _, bool readOnly) = Resolve(item, features, name)
                ?? throw new ArgumentException($"{item.ItemType.Name} has no settable property '{name}'.", nameof(name));
            if (readOnly || id.DeclaringType is not null)
            {
                throw new ArgumentException($"{name} cannot be written as a property element here.", nameof(name));
            }

            item.SetPropertyElement(id, text);
        }
    }

    /// <summary>Sets or resets a property of components (an attribute is written or removed).</summary>
    /// <param name="items">The components.</param>
    /// <param name="features">The features (to resolve attached layout properties).</param>
    /// <param name="name">The property name as listed.</param>
    /// <param name="text">The new value as text, or null to reset.</param>
    public static void Set(IReadOnlyList<XamlModelItem> items, FeatureHost features, string name, string? text)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name is "Name" or "x:Name")
        {
            SetName(items, text);
            return;
        }

        foreach (XamlModelItem item in items)
        {
            if (name == "x:Uid")
            {
                item.SetAttributeText((item.Service.XamlPrefix ?? throw new ArgumentException("The document does not declare the XAML namespace for x:Uid.", nameof(name))) + ":Uid", string.IsNullOrEmpty(text) ? null : text);
                continue;
            }

            (PropertyIdentifier id, Type type, bool readOnly) = Resolve(item, features, name)
                ?? throw new ArgumentException($"{item.ItemType.Name} has no settable property '{name}'.", nameof(name));
            if (readOnly)
            {
                throw new ArgumentException($"{name} is read-only.", nameof(name));
            }

            if (text is not null && typeof(ImageSource).IsAssignableFrom(type))
            {
                // An image source is a URI the surface resolves against the document; converting it here would load
                // the image relative to the process instead (and can end the surface host).
                if (!text.StartsWith('{') && !Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out _))
                {
                    throw new ArgumentException($"'{text}' is not a valid image URI for {name}.", nameof(text));
                }
            }
            else if (text is not null && !text.StartsWith('{') && type != typeof(object) && type != typeof(string))
            {
                try
                {
                    // The property's own converter when it has one (Width and Height take "Auto" through LengthConverter).
                    TypeConverter converter = id.DeclaringType is null && TypeDescriptor.GetProperties(item.ItemType)[id.Name] is { } descriptor
                        ? descriptor.Converter
                        : TypeDescriptor.GetConverter(type);
                    _ = converter.ConvertFromInvariantString(text);
                }
                catch (Exception e) when (e is FormatException or NotSupportedException or ArgumentException or InvalidOperationException or OverflowException
                    or IOException or UnauthorizedAccessException or UriFormatException)
                {
                    // Converters of files (Cursor, ImageSource) throw file errors for a path they cannot open: the value
                    // is refused like any other invalid one (Phase 15e).
                    throw new ArgumentException($"'{text}' is not a valid {type.Name} for {name}{(e is IOException or UnauthorizedAccessException ? $": {e.Message}" : ".")}", nameof(text), e);
                }
            }

            if (id.DeclaringType is null && (text is null || !text.StartsWith('{') || text.StartsWith("{}", StringComparison.Ordinal)) && ContentText(item, name) is { } written)
            {
                // The content property written as the element's text (<CheckBox>Agree</CheckBox>; Phase 16l, F2): the
                // text is replaced in place, never doubled by an attribute. Element text is never a markup extension, so
                // the attribute escape {} is dropped; spaces at the ends and line breaks would not survive XAML's
                // whitespace rules there, so such a value is refused.
                string value = text is not null && text.StartsWith("{}", StringComparison.Ordinal) ? text[2..] : text ?? string.Empty;
                if (value != value.Trim() || value.Contains('\n', StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal))
                {
                    throw new ArgumentException($"{item.ItemType.Name}'s {name} is written as its text, which cannot keep spaces at its ends or line breaks: edit it in the XAML.", nameof(text));
                }

                text = value;
                string raw = item.Service.Document.Text.Substring(written.Span.Start, written.Span.Length);
                int start = written.Span.Start + (raw.Length - raw.TrimStart().Length);
                int length = raw.Trim().Length;
                string escaped = (text ?? string.Empty).Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
                item.Service.Change($"Set {name}", () => item.Service.Apply([new SourceEdit(start, length, escaped)]));
                continue;
            }

            if (text is null)
            {
                item.Properties.Find(id).ClearValue();
            }
            else
            {
                item.Properties.Find(id).SetValue(text);
            }
        }
    }

    // The text of an element whose content property (`name`) is written as its only content: one text node, no elements.
    private static XamlText? ContentText(XamlModelItem item, string name)
    {
        if (item.ItemType.GetCustomAttribute<System.Windows.Markup.ContentPropertyAttribute>(inherit: true)?.Name != name)
        {
            return null;
        }

        XamlElement e = item.Element;
        if (e.Children.Any(c => c is XamlElement { IsPropertyElement: false } or XamlMarkup))
        {
            return null;
        }

        XamlText[] texts = [.. e.Children.OfType<XamlText>().Where(t => !t.IsWhitespace)];
        return texts.Length == 1 && e.Attribute(name) is null ? texts[0] : null;
    }

    // The header's Name box (Phase 16n): an existing x:Name or Name is rewritten in place; a new name is written as
    // x:Name (with the document's prefix of the XAML namespace), or as Name when the document does not declare it.
    private static void SetName(IReadOnlyList<XamlModelItem> items, string? text)
    {
        string? value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (items.FirstOrDefault(i => i.Inherited is not null && i.Name != value) is { } inherited)
        {
            throw new ArgumentException($"'{inherited.Name}' is inherited; its name cannot be changed.", nameof(text));
        }

        if (value is not null && !System.Text.RegularExpressions.Regex.IsMatch(value, @"^[\p{L}_][\p{L}\p{Nd}_]*$"))
        {
            throw new ArgumentException($"'{value}' is not a valid name: use letters, digits and underscores, starting with a letter or underscore.", nameof(text));
        }

        if (value is not null && items.Count > 1)
        {
            throw new ArgumentException("Several elements cannot have the same name.", nameof(text));
        }

        foreach (XamlModelItem item in items)
        {
            XamlElement e = item.Element;
            string? attribute = e.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Name", StringComparison.Ordinal) && item.Service.IsXamlPrefix(a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)]))?.Name
                ?? e.Attribute("Name")?.Name;
            if (attribute is not null || value is null)
            {
                if (attribute is not null)
                {
                    item.SetAttributeText(attribute, value);
                }

                continue;
            }

            // A new name goes first, right after the element's name, as Visual Studio writes it.
            string written = item.Service.XamlPrefix is { } x ? $"{x}:Name" : "Name";
            item.Service.Change("Set Name", () =>
                item.Service.Apply([new SourceEdit(item.Element.NameSpan.End, 0, $" {written}=\"{XamlEditor.EscapeAttribute(value, '"')}\"")]));
        }
    }

    // An inherited element keeps its name; one that its class keeps private cannot be changed at all.
    private static IEnumerable<PropertyRow> InheritedRows(XamlModelItem item, IEnumerable<PropertyRow> rows) => item.Inherited switch
    {
        null => rows,
        { IsReadOnly: true } => rows.Select(r => r with { IsReadOnly = true, HasEditor = false, CanCreate = false, IsBindable = false }),
        _ => rows.Select(r => r.Name == "Name" ? r with { IsReadOnly = true } : r),
    };

    private static IEnumerable<PropertyRow> Rows(XamlModelItem item, FeatureHost features)
    {
        object? live = LiveObject(item);
        Type type = item.ItemType;
        foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (HiddenNames.Contains(p.Name))
            {
                continue;
            }

            DependencyProperty? dp = FindDependencyProperty(type, p.Name);
            if (IsReference(p))
            {
                // Command: set from a binding or a resource, or a command's name.
                yield return Row(item, features, PropertyIdentifier.Of(p.Name), p.PropertyType, live, dp, Category(p.Name, p.PropertyType), readOnly: false);
                continue;
            }

            if (IsResourceValued(p))
            {
                // Template, ContentTemplate, ItemTemplate, ItemsPanel, Resources and CommandTarget, as Visual Studio lists
                // them: usually set from a resource or a binding (the marker's menu), or written in the XAML; the row
                // shows the expression, or the kind of object the XAML or a style gives it.
                PropertyRow row = Row(item, features, PropertyIdentifier.Of(p.Name), p.PropertyType, live, dp, Category(p.Name, p.PropertyType), readOnly: false);
                string? shown = row.ValueSource == "expression" ? row.DisplayValue
                    : row.ObjectType is { } written && p.PropertyType != typeof(ResourceDictionary) ? $"({written})"
                    : LiveValue(live, dp, p) is { } current && !(current is ResourceDictionary { Count: 0, MergedDictionaries.Count: 0 }) ? $"({current.GetType().Name})"
                    : null;
                yield return row with { DisplayValue = shown };
                continue;
            }

            if (!IsEditable(p))
            {
                // Collections and other values without a text form appear only when an editor handles them.
                if (p.GetIndexParameters().Length == 0 && features.GetAttributes<PropertyValueEditorAttribute>(type, p.Name).Count > 0)
                {
                    yield return new PropertyRow(p.Name, "Common", TypeName(p.PropertyType), CollectionText(LiveValue(live, dp, p)), IsReadOnly: true, "default", HasEditor: true, null);
                }
                else if (IsObjectValued(p))
                {
                    // An object without a text form (Effect, ContextMenu, Style; Phase 16n): its type, "New", and its
                    // properties as sub-rows once it is written as an object element.
                    PropertyRow row = Row(item, features, PropertyIdentifier.Of(p.Name), p.PropertyType, live, dp, Category(p.Name, p.PropertyType), readOnly: false);
                    yield return row with { DisplayValue = row.ObjectType ?? (row.ValueSource == "expression" ? row.DisplayValue : LiveTypeName(live, dp, p)), CanCreate = true, IsReadOnly = false };
                }

                continue;
            }

            PropertyRow editable = Row(item, features, PropertyIdentifier.Of(p.Name), p.PropertyType, live, dp, Category(p.Name, p.PropertyType), readOnly: false);
            yield return p.PropertyType == typeof(object) ? editable with { CanCreate = true } : editable;
        }

        var listed = new HashSet<string>(StringComparer.Ordinal);
        if (item.Parent is { } parent)
        {
            IReadOnlyList<PlacementAdapter> adapters = features.Get<PlacementAdapter>(item.ParentType ?? parent.ItemType);
            IEnumerable<PropertyIdentifier> attached = adapters.Count > 0 ? adapters[0].GetAttachedProperties(parent) : [];
            foreach (PropertyIdentifier id in attached)
            {
                DependencyProperty? dp = FindDependencyProperty(id.DeclaringType!, id.Name);
                listed.Add(id.ToString());
                yield return Row(item, features, id, dp?.PropertyType ?? typeof(string), live, dp, "Layout", readOnly: false);
            }
        }

        foreach ((PropertyIdentifier id, string category) in OtherAttached(item, live))
        {
            if (!listed.Add(id.ToString()))
            {
                continue;
            }

            DependencyProperty? dp = FindDependencyProperty(id.DeclaringType!, id.Name);
            yield return Row(item, features, id, dp?.PropertyType ?? typeof(string), live, dp, category, readOnly: false);
        }

        // x:Uid, when the document uses it (localization).
        if (item.Service.XamlPrefix is { } x && item.Service.Document.Elements.Any(e => e.Attribute($"{x}:Uid") is not null))
        {
            string? uid = item.Element.Attribute($"{x}:Uid")?.Value;
            yield return new PropertyRow("x:Uid", "Miscellaneous", "String", uid, IsReadOnly: false, uid is null ? "default" : "local", HasEditor: false, null, IsSet: uid is not null);
        }
    }

    // The attached properties every element gets (Phase 16n), and ScrollViewer's for an element with a template
    // ScrollViewer.
    private static IEnumerable<(PropertyIdentifier Id, string Category)> OtherAttached(XamlModelItem item, object? live)
    {
        Type type = item.ItemType;
        if (!typeof(FrameworkElement).IsAssignableFrom(type))
        {
            yield break;
        }

        foreach ((Type owner, string name, string category) in Everywhere)
        {
            if (owner == typeof(System.Windows.Input.KeyboardNavigation) && name == "IsTabStop" && type.GetProperty("IsTabStop") is not null)
            {
                continue;
            }

            yield return (PropertyIdentifier.Attached(owner, name), category);
        }

        if (item.ParentType?.IsAssignableTo(typeof(System.Windows.Controls.Panel)) == true)
        {
            // A panel's children are drawn in ZIndex order (Visual Studio lists it under Layout).
            yield return (PropertyIdentifier.Attached(typeof(System.Windows.Controls.Panel), "ZIndex"), "Layout");
        }

        if (live is FrameworkElement fe && live is not System.Windows.Controls.ScrollViewer && HasTemplateScrollViewer(fe))
        {
            foreach (string name in ScrollViewerNames)
            {
                yield return (PropertyIdentifier.Attached(typeof(System.Windows.Controls.ScrollViewer), name), "Layout");
            }
        }
    }

    private static bool HasTemplateScrollViewer(FrameworkElement element)
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(element);
        while (pending.Count > 0)
        {
            DependencyObject current = pending.Pop();
            int count = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(current, i);
                if (child is FrameworkElement { TemplatedParent: var owner } && !ReferenceEquals(owner, element))
                {
                    // Content of the element (its items or children), not its template.
                    continue;
                }

                if (child is System.Windows.Controls.ScrollViewer)
                {
                    return true;
                }

                pending.Push(child);
            }
        }

        return false;
    }

    /// <summary>
    /// The live object of an item: its view's, or for an object written inside a property element (an Effect, a
    /// transform of a TransformGroup) the value its owner's live object has there; null when there is none.
    /// </summary>
    internal static object? LiveObject(XamlModelItem item)
    {
        if (item.View?.PlatformObject is { } own)
        {
            return own;
        }

        if (!item.IsAttached || item.Parent is not XamlModelItem owner || LiveObject(owner) is not { } ownerLive)
        {
            return null;
        }

        int index = item.Element.Index;
        XamlElement ownerElement = owner.Element;
        try
        {
            foreach (XamlElement holder in ownerElement.Elements.Where(e => e.IsPropertyElement))
            {
                XamlElement[] values = [.. holder.Elements.Where(e => !e.IsPropertyElement)];
                int position = Array.FindIndex(values, e => e.Index == index);
                if (position < 0)
                {
                    continue;
                }

                object? value = ownerLive.GetType().GetProperty(holder.LocalName[(holder.LocalName.LastIndexOf('.') + 1)..])?.GetValue(ownerLive);
                return values.Length == 1 && value is not System.Collections.IList ? value : value is System.Collections.IList list && position < list.Count ? list[position] : null;
            }

            // A content child of an object whose content is a collection (a TransformGroup's transforms).
            XamlElement[] content = [.. ownerElement.Elements.Where(e => !e.IsPropertyElement)];
            int at = Array.FindIndex(content, e => e.Index == index);
            if (at >= 0 && ownerLive.GetType().GetCustomAttribute<System.Windows.Markup.ContentPropertyAttribute>(true)?.Name is { } contentName
                && ownerLive.GetType().GetProperty(contentName)?.GetValue(ownerLive) is System.Collections.IList items && at < items.Count)
            {
                return items[at];
            }
        }
        catch (Exception e) when (e is TargetInvocationException or InvalidOperationException or ArgumentException)
        {
            return null;
        }

        return null;
    }

    private static string? LiveTypeName(object? live, DependencyProperty? dp, PropertyInfo p)
    {
        try
        {
            // A Window root is drawn as a frame (a Border) and has its Window properties (found with a VB window):
            // a property the live object does not have has no live value, rather than failing the whole grid.
            object? value = live is DependencyObject d && dp is not null ? d.GetValue(dp) : live is not null && p.DeclaringType?.IsInstanceOfType(live) == true ? p.GetValue(live) : null;
            return value?.GetType().Name;
        }
        catch (Exception e) when (e is TargetInvocationException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    // A property whose value is an object without a text form (Effect, ContextMenu, Style, CacheMode; Phase 16n).
    private static bool IsObjectValued(PropertyInfo p)
    {
        if (p.SetMethod is not { IsPublic: true } || p.GetIndexParameters().Length > 0
            || p.GetCustomAttribute<BrowsableAttribute>() is { Browsable: false } || p.GetCustomAttribute<ObsoleteAttribute>() is not null)
        {
            return false;
        }

        Type t = p.PropertyType;
        return t.IsClass && t != typeof(string)
            && !typeof(System.Collections.IEnumerable).IsAssignableFrom(t) && !typeof(FrameworkTemplate).IsAssignableFrom(t)
            && !typeof(System.Windows.Data.BindingBase).IsAssignableFrom(t) && t != typeof(ResourceDictionary) && !typeof(Delegate).IsAssignableFrom(t);
    }

    private static PropertyRow Row(XamlModelItem item, FeatureHost features, PropertyIdentifier id, Type type, object? live, DependencyProperty? dp, string category, bool readOnly)
    {
        string name = id.ToString();
        string? source = name == "Name" ? item.Name : item.Properties.Find(id).SourceText;
        string valueSource;
        object? value = null;
        if (live is DependencyObject d && dp is not null)
        {
            value = d.GetValue(dp);
        }
        else if (live is not null && id.DeclaringType is null)
        {
            value = live.GetType().GetProperty(id.Name)?.GetValue(live);
        }
        else if (live is null && dp is not null)
        {
            // No live object (an object inside a property element the owner does not expose): the default.
            value = dp.DefaultMetadata.DefaultValue;
        }

        if (source is not null)
        {
            // {x:Null} is a value, not an expression (Phase 16n's arrange by source).
            valueSource = source.StartsWith('{') && !IsNull(source) ? "expression" : "local";
        }
        else if (live is DependencyObject o && dp is not null)
        {
            valueSource = DependencyPropertyHelper.GetValueSource(o, dp).BaseValueSource switch
            {
                BaseValueSource.Inherited => "inherited",
                BaseValueSource.Style or BaseValueSource.DefaultStyle or BaseValueSource.ImplicitStyleReference
                    or BaseValueSource.StyleTrigger or BaseValueSource.TemplateTrigger or BaseValueSource.DefaultStyleTrigger or BaseValueSource.ParentTemplate
                    or BaseValueSource.ParentTemplateTrigger => "style",
                // The loader's null Style on a root with an x:Class (no implicit style of its base type) is not the document's.
                BaseValueSource.Local when dp == FrameworkElement.StyleProperty && value is null => "default",
                // Not written in this document: an inherited element has it from its base class.
                BaseValueSource.Local => item.Inherited is null ? "local" : "inherited",
                _ => "default",
            };
        }
        else
        {
            valueSource = "default";
        }

        Type? editorType = EditorType(item, features, id.DeclaringType is null ? id.Name : name, type);
        // An unset TabIndex is int.MaxValue in WPF; show it as empty rather than 2147483647.
        string? display = source ?? (name == "TabIndex" && valueSource == "default" && value is int.MaxValue ? null : Display(value, type));
        XamlElement? element = item.PropertyElementObject(id);
        return new PropertyRow(name, category, TypeName(type), display, readOnly, valueSource, editorType is not null, StandardValues(type), dp is { ReadOnly: false } && !readOnly && name != "Name", item.PropertyElementMarkup(id),
            element?.Index ?? -1, element?.LocalName, IsSet: source is not null || item.Properties.Find(id).IsSet,
            ExtendedEditor: typeof(Extensibility.PropertyEditing.ExtendedPropertyValueEditor).IsAssignableFrom(editorType));
    }

    /// <summary>
    /// The value editor registered for a property: the <see cref="PropertyValueEditorAttribute"/> on the property, else on
    /// its value type; null when there is none.
    /// </summary>
    /// <param name="item">The component.</param>
    /// <param name="features">The features.</param>
    /// <param name="member">The property's member name (<c>Width</c>, or <c>Grid.Row</c> for an attached property).</param>
    /// <param name="valueType">The property's value type, or null when unknown.</param>
    /// <returns>The editor type, or null.</returns>
    public static Type? EditorType(XamlModelItem item, FeatureHost features, string member, Type? valueType)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(features);
        return features.GetAttributes<PropertyValueEditorAttribute>(item.ItemType, member).FirstOrDefault()?.EditorType
            ?? (valueType is null ? null : features.GetAttributes<PropertyValueEditorAttribute>(valueType, null).FirstOrDefault()?.EditorType);
    }

    // ------------------------------------------------------------ category editors (Phase 16d)

    // One instance per editor type: editors are stateless, and vendor constructors run once.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, Extensibility.PropertyEditing.CategoryEditor> CategoryEditorInstances = [];

    /// <summary>
    /// The category editors of a component (<see cref="CategoryEditorAttribute"/> on its type or a base type, from the
    /// metadata tables or the type itself), one per category: the most derived type's first, a design assembly's before
    /// the built-in ones. Each takes over the listed properties of its category it consumes. A failing editor is
    /// reported and left out.
    /// </summary>
    /// <param name="item">The component.</param>
    /// <param name="features">The features.</param>
    /// <param name="rows">The component's listed rows (name and category).</param>
    /// <returns>The editors.</returns>
    public static CategoryEditorRow[] CategoryEditors(XamlModelItem item, FeatureHost features, IEnumerable<(string Name, string Category)> rows)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(rows);
        (string Name, string Category)[] listed = [.. rows];
        var result = new List<CategoryEditorRow>();
        foreach ((Extensibility.PropertyEditing.CategoryEditor editor, string category) in CategoryEditorsOf(item, features))
        {
            var taken = new List<string>();
            try
            {
                foreach ((string name, string rowCategory) in listed)
                {
                    if (rowCategory == category && !name.Contains(':', StringComparison.Ordinal) && Identifier(item, features, name) is { } id
                        && editor.ConsumesProperty(id))
                    {
                        taken.Add(name);
                    }
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A failing editor is left out entirely: its category lists every row.
                features.ReportFailure(editor.GetType(), e);
                continue;
            }

            result.Add(new CategoryEditorRow(editor.GetType().FullName ?? editor.GetType().Name, category, category, [.. taken]));
        }

        return [.. result];
    }

    /// <summary>Creates the element of a component's category editor (Phase 16d), or null when it has no editor with that id.</summary>
    /// <param name="item">The component.</param>
    /// <param name="features">The features.</param>
    /// <param name="id">The editor's id (<see cref="CategoryEditorRow.Id"/>).</param>
    /// <returns>The editor's element, or null.</returns>
    public static FrameworkElement? CreateCategoryEditor(XamlModelItem item, FeatureHost features, string id) =>
        CreateCategoryEditor(item, features, id, out _);

    /// <summary>Creates the element of a component's category editor (Phase 16d), or null; names the editor's type.</summary>
    /// <param name="item">The component.</param>
    /// <param name="features">The features.</param>
    /// <param name="id">The editor's id (<see cref="CategoryEditorRow.Id"/>).</param>
    /// <param name="provider">The category editor's type, or null when there is none.</param>
    /// <returns>The editor's element, or null.</returns>
    public static FrameworkElement? CreateCategoryEditor(XamlModelItem item, FeatureHost features, string id, out Type? provider)
    {
        provider = null;
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(features);
        foreach ((Extensibility.PropertyEditing.CategoryEditor editor, string _) in CategoryEditorsOf(item, features))
        {
            if ((editor.GetType().FullName ?? editor.GetType().Name) != id)
            {
                continue;
            }

            provider = editor.GetType();
            try
            {
                return editor.CreateEditor(item);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                features.ReportFailure(editor.GetType(), e);
                return null;
            }
        }

        return null;
    }

    private static IEnumerable<(Extensibility.PropertyEditing.CategoryEditor Editor, string Category)> CategoryEditorsOf(XamlModelItem item, FeatureHost features)
    {
        var categories = new HashSet<string>(StringComparer.Ordinal);
        foreach (CategoryEditorAttribute attribute in features.GetAttributes<CategoryEditorAttribute>(item.ItemType, null))
        {
            Extensibility.PropertyEditing.CategoryEditor editor;
            string category;
            try
            {
                editor = CategoryEditorInstances.GetValue(attribute.EditorType, t => (Extensibility.PropertyEditing.CategoryEditor)Activator.CreateInstance(t)!);
                category = editor.TargetCategory;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                features.ReportFailure(attribute.EditorType, e is TargetInvocationException { InnerException: { } inner } ? inner : e);
                continue;
            }

            if (categories.Add(category))
            {
                yield return (editor, category);
            }
        }
    }

    // The identifier of a listed name: the element's own property, or an attached one the grid lists.
    private static PropertyIdentifier? Identifier(XamlModelItem item, FeatureHost features, string name) =>
        !name.Contains('.', StringComparison.Ordinal) ? PropertyIdentifier.Of(name) : Resolve(item, features, name)?.Id;

    private static bool IsNull(string source) =>
        System.Text.RegularExpressions.Regex.IsMatch(source, @"^\{\s*([A-Za-z_][\w.-]*:)?Null\s*\}$");

    private static IEnumerable<EventRow> Events(XamlModelItem item)
    {
        foreach (EventInfo e in item.ItemType.GetEvents(BindingFlags.Public | BindingFlags.Instance))
        {
            if (e.GetCustomAttribute<BrowsableAttribute>() is { Browsable: false } || e.GetCustomAttribute<ObsoleteAttribute>() is not null)
            {
                continue;
            }

            yield return new EventRow(e.Name, "Events", item.Element.Attribute(e.Name)?.Value);
        }
    }

    /// <summary>Resolves a listed name to its identifier, value type and whether it is read-only.</summary>
    /// <param name="item">The component.</param>
    /// <param name="features">The features (placement adapters).</param>
    /// <param name="name">The name as listed.</param>
    /// <returns>The identifier, type and read-only flag, or null when the name is not a settable property.</returns>
    public static (PropertyIdentifier Id, Type Type, bool ReadOnly)? Resolve(XamlModelItem item, FeatureHost features, string name)
    {
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            PropertyInfo? p = item.ItemType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            // Object values (Phase 16n) too: reset, resources, bindings and markup; text is refused by the converter check.
            return p is not null && !HiddenNames.Contains(name) && (IsEditable(p) || IsObjectValued(p) || IsReference(p) || IsResourceValued(p)) ? (PropertyIdentifier.Of(name), p.PropertyType, false) : null;
        }

        PropertyIdentifier? id = null;
        if (item.Parent is { } parent && features.Get<PlacementAdapter>(item.ParentType ?? parent.ItemType) is { Count: > 0 } adapters)
        {
            id = adapters[0].GetAttachedProperties(parent).Cast<PropertyIdentifier?>().FirstOrDefault(i => i!.Value.ToString() == name);
        }

        if (id is null && typeof(FrameworkElement).IsAssignableFrom(item.ItemType))
        {
            // The attached properties every element lists (Phase 16n), and ScrollViewer's.
            id = Everywhere.Select(e => PropertyIdentifier.Attached(e.Owner, e.Name))
                .Concat(ScrollViewerNames.Select(n => PropertyIdentifier.Attached(typeof(System.Windows.Controls.ScrollViewer), n)))
                .Concat(item.ParentType?.IsAssignableTo(typeof(System.Windows.Controls.Panel)) == true ? [PropertyIdentifier.Attached(typeof(System.Windows.Controls.Panel), "ZIndex")] : [])
                .Cast<PropertyIdentifier?>().FirstOrDefault(i => i!.Value.ToString() == name);
        }

        return id is { } found ? (found, FindDependencyProperty(found.DeclaringType!, found.Name)?.PropertyType ?? typeof(string), false) : null;
    }

    // A command: no text form of its own but a command's name (ApplicationCommands.Copy), set from a binding
    // or a resource. Templates stay off the list: Edit Template makes and applies them.
    // A template, a resource dictionary or an element reference: no text form, set from a resource or a binding.
    private static bool IsResourceValued(PropertyInfo p) =>
        p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0
        && p.GetCustomAttribute<BrowsableAttribute>() is not { Browsable: false } && p.GetCustomAttribute<ObsoleteAttribute>() is null
        && (typeof(FrameworkTemplate).IsAssignableFrom(p.PropertyType) || p.PropertyType == typeof(ResourceDictionary)
            || p.PropertyType == typeof(System.Windows.IInputElement));

    /// <summary>
    ///  A collection's text in the grid: its number of items ("(3 Items)", "(1 Item)", "(0 Items)"), so a collection with
    ///  items does not look empty; "(Collection)" when it cannot be counted (no live view).
    /// </summary>
    internal static string CollectionText(object? value)
    {
        try
        {
            return value is not System.Collections.ICollection collection ? "(Collection)"
                : collection.Count == 1 ? "(1 Item)"
                : string.Create(CultureInfo.InvariantCulture, $"({collection.Count} Items)");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return "(Collection)";
        }
    }

    private static object? LiveValue(object? live, DependencyProperty? dp, PropertyInfo p)
    {
        try
        {
            return live is DependencyObject d && dp is not null ? d.GetValue(dp) : live is not null ? p.GetValue(live) : null;
        }
        catch (Exception e) when (e is TargetInvocationException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsReference(PropertyInfo p) =>
        p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0
        && p.GetCustomAttribute<BrowsableAttribute>() is not { Browsable: false } && p.GetCustomAttribute<ObsoleteAttribute>() is null
        && p.PropertyType == typeof(System.Windows.Input.ICommand);

    private static bool IsEditable(PropertyInfo p)
    {
        if (p.SetMethod is not { IsPublic: true } || p.GetIndexParameters().Length > 0
            || p.GetCustomAttribute<BrowsableAttribute>() is { Browsable: false } || p.GetCustomAttribute<ObsoleteAttribute>() is not null)
        {
            return false;
        }

        Type t = p.PropertyType;
        if (t == typeof(string) || t == typeof(object) || t.IsPrimitive || t.IsEnum || t == typeof(double) || t == typeof(decimal))
        {
            return true;
        }

        if (Nullable.GetUnderlyingType(t) is { } inner && (inner.IsPrimitive || inner.IsEnum))
        {
            return true;
        }

        if (typeof(System.Collections.IEnumerable).IsAssignableFrom(t) || typeof(FrameworkTemplate).IsAssignableFrom(t) || t == typeof(Style)
            || typeof(System.Windows.Data.BindingBase).IsAssignableFrom(t) || t == typeof(ResourceDictionary))
        {
            return false;
        }

        TypeConverter converter = TypeDescriptor.GetConverter(t);
        return converter.CanConvertFrom(typeof(string)) && converter.CanConvertTo(typeof(string));
    }

    internal static DependencyProperty? FindDependencyProperty(Type type, string name)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            if (t.GetField(name + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)?.GetValue(null) is DependencyProperty dp)
            {
                return dp;
            }
        }

        return null;
    }

    private static string Category(string name, Type type)
    {
        if (CommonNames.Contains(name))
        {
            return "Common";
        }

        if (LayoutNames.Contains(name))
        {
            return "Layout";
        }

        if (TransformNames.Contains(name))
        {
            return "Transform";
        }

        if (name == "Effect")
        {
            return "Appearance";
        }

        if (typeof(Brush).IsAssignableFrom(type))
        {
            return "Brush";
        }

        if (name.StartsWith("Font", StringComparison.Ordinal) || name.StartsWith("Text", StringComparison.Ordinal) || name is "LineHeight" or "TextAlignment" or "TextWrapping" or "TextTrimming")
        {
            return "Text";
        }

        if (name.StartsWith("Border", StringComparison.Ordinal) || name is "Stroke" or "StrokeThickness" or "Fill" or "CornerRadius")
        {
            return "Appearance";
        }

        return "Miscellaneous";
    }

    private static int CategoryOrder(string category) => category switch
    {
        "Common" => 0,
        "Layout" => 1,
        "Brush" => 2,
        "Appearance" => 3,
        "Text" => 4,
        "Transform" => 5,
        "Accessibility" => 6,
        _ => 7,
    };

    internal static string TypeName(Type type) => Nullable.GetUnderlyingType(type) is { } inner ? inner.Name + "?" : type.Name;

    internal static string? Display(object? value, Type type)
    {
        if (value is null)
        {
            return null;
        }

        if (value is double d)
        {
            return double.IsNaN(d) ? "Auto" : d.ToString(CultureInfo.InvariantCulture);
        }

        try
        {
            return TypeDescriptor.GetConverter(type == typeof(object) ? value.GetType() : type).ConvertToInvariantString(value);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidCastException or ArgumentException)
        {
            return value.ToString();
        }
    }

    /// <summary>The values the property grid offers for a type (enumerations, booleans, fonts, cursors), or null; XAML completion offers them too (Phase 16f).</summary>
    /// <param name="type">The property's type.</param>
    /// <returns>The values, or null.</returns>
    public static string[]? StandardValues(Type type)
    {
        Type t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(bool))
        {
            return ["True", "False"];
        }

        if (t == typeof(System.Windows.Media.FontFamily))
        {
            return FontFamilies.Value;
        }

        if (t == typeof(System.Windows.Input.Cursor))
        {
            return CursorNames.Value;
        }

        // The font structs with named values (FontWeights, FontStyles, FontStretches), lightest or narrowest first.
        if (t == typeof(System.Windows.FontWeight))
        {
            return FontWeightNames.Value;
        }

        if (t == typeof(System.Windows.FontStyle))
        {
            return FontStyleNames.Value;
        }

        if (t == typeof(System.Windows.FontStretch))
        {
            return FontStretchNames.Value;
        }

        return t.IsEnum ? Enum.GetNames(t) : null;
    }

    private static readonly Lazy<string[]> FontWeightNames = new(() => NamedValues<System.Windows.FontWeight>(typeof(System.Windows.FontWeights), w => w.ToOpenTypeWeight()));

    private static readonly Lazy<string[]> FontStyleNames = new(() => NamedValues<System.Windows.FontStyle>(typeof(System.Windows.FontStyles), _ => 0));

    private static readonly Lazy<string[]> FontStretchNames = new(() => NamedValues<System.Windows.FontStretch>(typeof(System.Windows.FontStretches), s => s.ToOpenTypeStretch()));

    // The public static properties of a values class (FontWeights...) of a type, in order of a measure, then as declared.
    private static string[] NamedValues<T>(Type values, Func<T, int> order) =>
        [.. values.GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(T))
            .Select((p, i) => (p.Name, Order: order((T)p.GetValue(null)!), Index: i))
            .OrderBy(v => v.Order).ThenBy(v => v.Index)
            .Select(v => v.Name)];

    // The font families the renderer has (the property grid offers them, and still takes any name).
    private static readonly Lazy<string[]> FontFamilies = new(() =>
    {
        try
        {
            return [.. System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return ["Segoe UI"];
        }
    });

    private static readonly Lazy<string[]> CursorNames = new(() =>
        [.. typeof(System.Windows.Input.Cursors).GetProperties(BindingFlags.Public | BindingFlags.Static).Select(p => p.Name).Order(StringComparer.Ordinal)]);
}
