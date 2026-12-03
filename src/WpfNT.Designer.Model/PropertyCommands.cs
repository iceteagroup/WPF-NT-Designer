// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model;

/// <summary>A type "New" offers for a property.</summary>
/// <param name="TypeId">The id (<c>assembly:Namespace.Type</c>).</param>
/// <param name="Name">The type name.</param>
public sealed record NewType(string TypeId, string Name);

/// <summary>A system resource key (Phase 16n).</summary>
/// <param name="Key">The key as listed (<c>SystemColors.ControlBrushKey</c>).</param>
/// <param name="TypeName">The resource's type name.</param>
/// <param name="Markup">The value written for it, with the document's prefixes (<c>{DynamicResource {x:Static SystemColors.ControlBrushKey}}</c>).</param>
public sealed record SystemResource(string Key, string TypeName, string Markup);

/// <summary>
/// The property grid's commands beyond setting text (Phase 16n): Convert to Local Value, "New" for object values, system
/// resources, and Visual Studio's Transform editor.
/// </summary>
public static class PropertyCommands
{
    /// <summary>The transforms the Transform editor writes, in Visual Studio's order within a <c>TransformGroup</c>.</summary>
    public static readonly IReadOnlyList<string> TransformOrder = ["ScaleTransform", "SkewTransform", "RotateTransform", "TranslateTransform"];

    private static readonly Dictionary<string, string[]> TransformProperties = new(StringComparer.Ordinal)
    {
        ["ScaleTransform"] = ["ScaleX", "ScaleY", "CenterX", "CenterY"],
        ["SkewTransform"] = ["AngleX", "AngleY", "CenterX", "CenterY"],
        ["RotateTransform"] = ["Angle", "CenterX", "CenterY"],
        ["TranslateTransform"] = ["X", "Y"],
    };

    /// <summary>
    /// Convert to Local Value: writes a property's current value (from a binding or a resource) as text, on every
    /// component. Refused when the value has no text form.
    /// </summary>
    /// <param name="items">The components.</param>
    /// <param name="features">The features (to resolve attached layout properties).</param>
    /// <param name="name">The property name as listed.</param>
    public static void ConvertToLocal(IReadOnlyList<XamlModelItem> items, FeatureHost features, string name)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (XamlModelItem item in items)
        {
            (PropertyIdentifier id, Type type, bool _) = PropertyGrid.Resolve(item, features, name)
                ?? throw new ArgumentException($"{item.ItemType.Name} has no settable property '{name}'.", nameof(name));
            object? live = PropertyGrid.LiveObject(item);
            DependencyProperty? dp = PropertyGrid.FindDependencyProperty(id.DeclaringType ?? item.ItemType, id.Name);
            object? value = live is DependencyObject d && dp is not null ? d.GetValue(dp)
                : live is not null && id.DeclaringType is null ? live.GetType().GetProperty(id.Name)?.GetValue(live)
                : throw new ArgumentException($"The current value of {name} is not known: the element is not on the surface.", nameof(items));
            string? text = value switch
            {
                null => null,
                Brush and not SolidColorBrush => null,
                string s => s,
                _ when value.GetType().IsClass && TypeDescriptor.GetConverter(value) is { } c && (!c.CanConvertFrom(typeof(string)) || !c.CanConvertTo(typeof(string))) => null,
                _ => PropertyGrid.Display(value, type == typeof(object) ? value.GetType() : type),
            };
            if (text is null)
            {
                throw new ArgumentException(value is null
                    ? $"{name} has no current value to keep."
                    : $"The current value of {name} ({value.GetType().Name}) has no text form; set it in the XAML.", nameof(name));
            }

            PropertyGrid.Set([item], features, name, text);
        }
    }

    /// <summary>The types "New" offers for a property: concrete types assignable to it, the property's own first.</summary>
    /// <param name="item">The component.</param>
    /// <param name="features">The features (to resolve attached layout properties).</param>
    /// <param name="name">The property name.</param>
    /// <param name="assemblies">The project's assemblies, searched after WPF's.</param>
    public static NewType[] NewTypes(XamlModelItem item, FeatureHost features, string name, IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(item);
        Type target = PropertyType(item, features, name);
        // An object property (Content, ToolTip, Tag) takes any element; offer elements rather than every class.
        Type wanted = target == typeof(object) ? typeof(FrameworkElement) : target;
        IEnumerable<Assembly> search = new[] { typeof(FrameworkElement).Assembly, typeof(UIElement).Assembly }.Concat(assemblies).Distinct();
        var types = new List<Type>();
        foreach (Assembly assembly in search)
        {
            Type[] exported;
            try
            {
                exported = assembly.GetExportedTypes();
            }
            catch (Exception e) when (e is ReflectionTypeLoadException or NotSupportedException or FileNotFoundException)
            {
                continue;
            }

            bool framework = assembly == typeof(FrameworkElement).Assembly || assembly == typeof(UIElement).Assembly;
            types.AddRange(exported.Where(t => IsCreatable(t, wanted) && (!framework || t.Namespace?.StartsWith("System.Windows", StringComparison.Ordinal) == true)));
        }

        // The type named like the property first (ToolTip for ToolTip), then the property's own type, then by name.
        return [.. types.Distinct()
            .OrderBy(t => t.Name == name ? 0 : t == target ? 1 : 2)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ThenBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => new NewType(TypeId(t), t.Name))];
    }

    /// <summary>The id of a type for <see cref="New"/>.</summary>
    public static string TypeId(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return $"{type.Assembly.GetName().Name}:{type.FullName}";
    }

    /// <summary>Resolves a type id among the loaded assemblies, or null.</summary>
    public static Type? ResolveTypeId(string typeId, IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(typeId);
        int colon = typeId.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return null;
        }

        string assemblyName = typeId[..colon];
        string fullName = typeId[(colon + 1)..];
        return new[] { typeof(FrameworkElement).Assembly, typeof(UIElement).Assembly }.Concat(assemblies).Concat(AppDomain.CurrentDomain.GetAssemblies())
            .Where(a => a.GetName().Name == assemblyName)
            .Select(a => a.GetType(fullName, throwOnError: false))
            .FirstOrDefault(t => t is not null);
    }

    /// <summary>
    /// "New": sets a property of components to a new, empty object of a type, written as a property element
    /// (<c>&lt;Button.ToolTip&gt;&lt;ToolTip/&gt;&lt;/Button.ToolTip&gt;</c>), declaring the type's namespace when needed.
    /// </summary>
    public static void New(IReadOnlyList<XamlModelItem> items, FeatureHost features, string name, Type type)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(type);
        foreach (XamlModelItem item in items)
        {
            (PropertyIdentifier id, Type target, bool _) = PropertyGrid.Resolve(item, features, name) ?? ResolveObject(item, name)
                ?? throw new ArgumentException($"{item.ItemType.Name} has no settable property '{name}'.", nameof(name));
            if (id.DeclaringType is not null)
            {
                throw new ArgumentException($"{name} cannot be written as a property element here.", nameof(name));
            }

            if (!IsCreatable(type, target == typeof(object) ? typeof(object) : target))
            {
                throw new ArgumentException($"A {type.Name} cannot be the value of {name}.", nameof(type));
            }

            string prefix = item.Service.PrefixFor(type);
            item.SetPropertyElement(id, prefix.Length == 0 ? $"<{type.Name}/>" : $"<{prefix}:{type.Name}/>");
        }
    }

    /// <summary>
    /// The system resources (the <c>*Key</c> properties of <c>SystemColors</c>, <c>SystemFonts</c> and
    /// <c>SystemParameters</c>) whose value fits a type; every one when the type is null. Their types come from the
    /// property each key belongs to (<c>ControlBrush</c> for <c>ControlBrushKey</c>), read from metadata only.
    /// </summary>
    /// <param name="item">A component of the document (for its prefixes).</param>
    /// <param name="propertyType">The property's type, or null.</param>
    public static SystemResource[] SystemResources(XamlModelItem item, Type? propertyType)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (propertyType == typeof(object))
        {
            // Every key fits an object property; listing them all says nothing.
            return [];
        }

        string? x = item.Service.XamlPrefix;
        // Read only: listing never declares a namespace (PrefixFor would).
        if (item.Service.WpfPrefix is not { } prefix)
        {
            return [];
        }

        var result = new List<SystemResource>();
        foreach (Type owner in new[] { typeof(SystemColors), typeof(SystemFonts), typeof(SystemParameters) })
        {
            foreach (PropertyInfo key in owner.GetProperties(BindingFlags.Public | BindingFlags.Static)
                .Where(p => p.Name.EndsWith("Key", StringComparison.Ordinal) && typeof(ResourceKey).IsAssignableFrom(p.PropertyType))
                .OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                Type? valueType = owner.GetProperty(key.Name[..^3], BindingFlags.Public | BindingFlags.Static)?.PropertyType;
                if (valueType is null || (propertyType is not null && !propertyType.IsAssignableFrom(valueType)))
                {
                    continue;
                }

                string reference = $"{(prefix.Length == 0 ? string.Empty : prefix + ":")}{owner.Name}.{key.Name}";
                string markup = x is null ? $"{{DynamicResource {reference}}}" : $"{{DynamicResource {{{x}:Static {reference}}}}}";
                result.Add(new SystemResource($"{owner.Name}.{key.Name}", valueType.Name, markup));
            }
        }

        return [.. result];
    }

    /// <summary>
    /// Visual Studio's Transform editor: sets properties of the transforms of a Transform property
    /// (<c>RotateTransform.Angle</c>, …; null or the default removes the attribute). An existing transform (a single one,
    /// or a group in any order) is edited in place and keeps its order; a transform the value lacks is added after the
    /// others; with no transform yet, Visual Studio's <c>TransformGroup</c> (Scale, Skew, Rotate, Translate) is written.
    /// </summary>
    public static void SetTransform(IReadOnlyList<XamlModelItem> items, FeatureHost features, string name, IReadOnlyList<(string Name, string? Text)> values)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(values);
        var byKind = new Dictionary<string, List<(string Property, string? Text)>>(StringComparer.Ordinal);
        foreach ((string valueName, string? text) in values)
        {
            int dot = valueName.IndexOf('.', StringComparison.Ordinal);
            string kind = dot > 0 ? valueName[..dot] : string.Empty;
            string property = dot > 0 ? valueName[(dot + 1)..] : valueName;
            if (!TransformProperties.TryGetValue(kind, out string[]? known) || !known.Contains(property))
            {
                throw new ArgumentException($"'{valueName}' is not a property of the Transform editor.", nameof(values));
            }

            if (text is not null && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                throw new ArgumentException($"'{text}' is not a number for {valueName}.", nameof(values));
            }

            (byKind.TryGetValue(kind, out var list) ? list : byKind[kind] = []).Add((property, text));
        }

        foreach (XamlModelItem item in items)
        {
            (PropertyIdentifier id, Type type, bool _) = PropertyGrid.Resolve(item, features, name)
                ?? throw new ArgumentException($"{item.ItemType.Name} has no settable property '{name}'.", nameof(name));
            if (!typeof(Transform).IsAssignableFrom(type) || id.DeclaringType is not null)
            {
                throw new ArgumentException($"{name} is not a Transform property.", nameof(name));
            }

            item.Service.Change($"Set {name}", () => SetTransform(item, id, byKind));
        }
    }

    private static void SetTransform(XamlModelItem item, PropertyIdentifier id, Dictionary<string, List<(string Property, string? Text)>> byKind)
    {
        XamlElement? value = item.PropertyElementObject(id);
        if (value is null && item.Properties.Find(id).SourceText is { } written)
        {
            // A resource, a binding or a matrix written as an attribute is not overwritten.
            throw new ArgumentException(written.TrimStart().StartsWith('{')
                ? $"{id.Name} is set to {written}; reset it before editing the transform."
                : $"{id.Name} is written as \"{written}\"; reset it or edit it in the XAML.");
        }

        if (value is null)
        {
            // Nothing to edit in place (unset): Visual Studio's group.
            IEnumerable<string> lines = TransformOrder.Select(kind => Element(kind, byKind.TryGetValue(kind, out var v) ? v : []));
            item.SetPropertyElement(id, $"<TransformGroup>\n    {string.Join("\n    ", lines)}\n</TransformGroup>");
            return;
        }

        if (value.LocalName == "TransformGroup")
        {
            foreach ((string kind, List<(string Property, string? Text)> list) in byKind)
            {
                XamlElement group = item.PropertyElementObject(id)!;
                XamlElement holder = group.Elements.FirstOrDefault(e => e.LocalName == "TransformGroup.Children") ?? group;
                if (holder.Elements.FirstOrDefault(e => e.LocalName == kind) is { } existing)
                {
                    SetAttributes(item, existing.Index, list);
                }
                else
                {
                    // Added after the transforms the group has, so the existing order is kept.
                    item.Service.Apply(XamlEditor.InsertElement(item.Service.Document, holder, holder.Elements.Count(e => !e.IsPropertyElement), Element(kind, list)));
                }
            }

            return;
        }

        if (!TransformProperties.ContainsKey(value.LocalName))
        {
            throw new ArgumentException($"{id.Name} is a {value.LocalName}; edit it in the XAML.");
        }

        // A single transform: its own values in place; another kind makes it a group, the existing transform first.
        if (byKind.TryGetValue(value.LocalName, out var own))
        {
            SetAttributes(item, value.Index, own);
        }

        string[] others = [.. byKind.Keys.Where(k => k != value.LocalName)];
        if (others.Length == 0)
        {
            return;
        }

        string existingMarkup = item.PropertyElementMarkup(id)!;
        IEnumerable<string> added = TransformOrder.Where(others.Contains).Select(kind => Element(kind, byKind[kind]));
        string body = string.Join("\n", existingMarkup.Split('\n').Select(l => "    " + l).Concat(added.Select(a => "    " + a)));
        item.SetPropertyElement(id, $"<TransformGroup>\n{body}\n</TransformGroup>");
    }

    private static void SetAttributes(XamlModelItem item, int index, List<(string Property, string? Text)> values)
    {
        foreach ((string property, string? text) in values)
        {
            XamlElement element = item.Service.Document.Elements[index];
            string? written = IsDefault(property, text) ? null : Number(text!);
            if (written is null)
            {
                if (element.Attribute(property) is not null)
                {
                    item.Service.Apply(XamlEditor.RemoveAttribute(item.Service.Document, element, property));
                }
            }
            else if (element.Attribute(property)?.Value != written)
            {
                item.Service.Apply(XamlEditor.SetAttribute(item.Service.Document, element, property, written));
            }
        }
    }

    private static string Element(string kind, IEnumerable<(string Property, string? Text)> values)
    {
        IEnumerable<string> attributes = values.Where(v => !IsDefault(v.Property, v.Text)).Select(v => $" {v.Property}=\"{Number(v.Text!)}\"");
        return $"<{kind}{string.Concat(attributes)}/>";
    }

    private static bool IsDefault(string property, string? text) =>
        text is null || double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) == (property is "ScaleX" or "ScaleY" ? 1 : 0);

    private static string Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);

    private static Type PropertyType(XamlModelItem item, FeatureHost features, string name) =>
        (PropertyGrid.Resolve(item, features, name) ?? ResolveObject(item, name))?.Type
        ?? throw new ArgumentException($"{item.ItemType.Name} has no settable property '{name}'.", nameof(name));

    // An object-valued property (no text form) is not resolved by the grid's Resolve, which takes text values.
    private static (PropertyIdentifier Id, Type Type, bool ReadOnly)? ResolveObject(XamlModelItem item, string name) =>
        name.Contains('.', StringComparison.Ordinal) || item.ItemType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is not { SetMethod.IsPublic: true } p
            ? null
            : (PropertyIdentifier.Of(name), p.PropertyType, false);

    private static bool IsCreatable(Type t, Type target) =>
        t.IsPublic && t.IsClass && !t.IsAbstract && !t.IsGenericTypeDefinition && target.IsAssignableFrom(t)
        && t.GetConstructor(Type.EmptyTypes) is not null
        && t.GetCustomAttribute<ObsoleteAttribute>() is null
        && t.GetCustomAttribute<EditorBrowsableAttribute>() is not { State: EditorBrowsableState.Never }
        && t.GetCustomAttribute<BrowsableAttribute>() is not { Browsable: false }
        && !typeof(Window).IsAssignableFrom(t);
}
