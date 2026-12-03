// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Xaml;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>
/// The items of <c>d:ItemsSource="{d:SampleData ItemCount=5}"</c> (Phase 16p), as Visual Studio 2019 16.10 and
/// later generates them for a ListBox, ListView or DataGrid: five items by default; each has one property per binding
/// path of the control's item template or columns (<c>{Binding FirstName}</c>), with a value of the bound property's
/// type; paths bound only through a converter get none. A control without such bindings gets items with a Name and a
/// Value. <c>d:SampleData</c> is a Visual Studio
/// designer extension, not a WPF or WPF NT type, so the designer builds the items itself; WPF NT's bindings read them
/// through their type descriptor.
/// </summary>
internal static partial class SampleData
{
    /// <summary>The number of items when ItemCount is not given (Visual Studio's default).</summary>
    public const int DefaultCount = 5;

    private const int MaxCount = 1000;

    /// <summary>Creates the items for an items control element.</summary>
    /// <param name="element">The element that has <c>d:ItemsSource</c>.</param>
    /// <param name="arguments">What follows <c>d:SampleData</c> in the markup extension (such as <c>ItemCount=2</c>).</param>
    public static IEnumerable Create(XamlElement element, string arguments)
    {
        int count = CountPattern().Match(arguments) is { Success: true } m
            && int.TryParse(m.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 0, MaxCount) : DefaultCount;
        List<(string Name, Type Type)> properties = Properties(element);
        if (properties.Count == 0)
        {
            properties = [("Name", typeof(string)), ("Value", typeof(int))];
        }

        var list = new SampleItemList(properties.Select(p => new SampleProperty(p.Name, p.Type)).ToArray());
        for (int i = 1; i <= count; i++)
        {
            list.Add(new SampleItem(list.Properties, properties.Select(p => Value(p.Name, p.Type, i)).ToArray()));
        }

        return list;
    }

    // The binding paths under the element (its item template, its columns) and the type each is bound to; the first
    // segment of a path only ({Binding Address.City} gives Address). DisplayMemberPath counts as a string path.
    private static List<(string Name, Type Type)> Properties(XamlElement element)
    {
        var found = new List<(string Name, Type Type)>();
        void Add(string name, Type type)
        {
            if (!found.Any(f => f.Name == name))
            {
                found.Add((name, type));
            }
        }

        if (element.Attribute("DisplayMemberPath") is { } display && FirstSegment(display.Value) is { } member)
        {
            Add(member, typeof(string));
        }

        XamlSchemaContext schema = System.Windows.Markup.XamlReader.GetWpfSchemaContext();
        foreach (XamlElement e in Descendants(element))
        {
            foreach (XamlAttribute attribute in e.Attributes)
            {
                foreach ((string path, bool converted) in BindingPaths(attribute.Value))
                {
                    // Through a converter the bound property's type says nothing of the data's, and a converter that
                    // casts its value (WPF NT does not catch what a converter throws) would fail on a made-up one: no
                    // value for it; the binding shows its fallback.
                    if (!converted)
                    {
                        Add(path, TargetType(schema, e, attribute.Name));
                    }
                }
            }
        }

        return found;
    }

    private static IEnumerable<XamlElement> Descendants(XamlElement element)
    {
        foreach (XamlElement child in element.Elements)
        {
            yield return child;
            foreach (XamlElement d in Descendants(child))
            {
                yield return d;
            }
        }
    }

    // The paths of the {Binding …} extensions in an attribute value that bind to the data item (not to an element, a
    // relative source or a source of their own), and whether each goes through a converter.
    internal static IEnumerable<(string Path, bool Converted)> BindingPaths(string value)
    {
        int start = 0;
        while ((start = value.IndexOf('{', start)) >= 0)
        {
            int end = start + 1;
            for (int depth = 1; end < value.Length && depth > 0; end++)
            {
                depth += value[end] switch { '{' => 1, '}' => -1, _ => 0 };
            }

            string inner = value[(start + 1)..Math.Max(start + 1, end - 1)].Trim();
            start++;
            if (!BindingPattern().IsMatch(inner) || SourcePattern().IsMatch(inner))
            {
                continue;
            }

            string arguments = inner[(inner.IndexOf("Binding", StringComparison.Ordinal) + "Binding".Length)..];
            string? path = PathPattern().Match(arguments) is { Success: true } named ? named.Groups["path"].Value
                : arguments.Split(',')[0].Trim() is { Length: > 0 } first && !first.Contains('=', StringComparison.Ordinal) ? first : null;
            if (path is not null && FirstSegment(path) is { } segment)
            {
                yield return (segment, ConverterPattern().IsMatch(arguments));
            }
        }
    }

    private static string? FirstSegment(string path)
    {
        string segment = path.Trim().Split('.', '[', '/')[0].Trim();
        return segment.Length > 0 && (char.IsLetter(segment[0]) || segment[0] == '_') && segment.All(c => char.IsLetterOrDigit(c) || c == '_') ? segment : null;
    }

    // The type of the property an attribute sets; a DataGrid check box column's Binding is a bool, the other columns'
    // bindings strings. Unknown: string.
    private static Type TargetType(XamlSchemaContext schema, XamlElement element, string attribute)
    {
        if (element.LocalName == "DataGridCheckBoxColumn" && attribute == "Binding")
        {
            return typeof(bool);
        }

        // The other columns' bindings (Phase 16e) are typed BindingBase: their cells show text (a text column's Binding,
        // a combo box column's SelectedItemBinding, a hyperlink column's Binding and ContentBinding).
        if (element.LocalName.StartsWith("DataGrid", StringComparison.Ordinal) && element.LocalName.EndsWith("Column", StringComparison.Ordinal)
            && attribute.EndsWith("Binding", StringComparison.Ordinal))
        {
            return typeof(string);
        }

        try
        {
            if (element.NamespaceUri is { } ns && !attribute.Contains(':', StringComparison.Ordinal) && !attribute.Contains('.', StringComparison.Ordinal)
                && schema.GetXamlType(new System.Xaml.Schema.XamlTypeName(ns, element.LocalName)) is { } type
                && type.GetMember(attribute)?.Type?.UnderlyingType is { } propertyType)
            {
                return propertyType;
            }
        }
        catch (Exception e) when (e is XamlException or InvalidOperationException or ArgumentException or TypeLoadException)
        {
        }

        return typeof(string);
    }

    // The value of item n (1-based) for a property: text names the property and the item ("FirstName 1"); numbers,
    // flags, dates and enumerations vary by item; other types (images, brushes) stay empty.
    private static object? Value(string name, Type type, int n)
    {
        Type t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(string) || t == typeof(object))
        {
            return $"{name} {n}";
        }

        if (t == typeof(bool))
        {
            return n % 2 == 1;
        }

        if (t.IsEnum)
        {
            Array values = Enum.GetValues(t);
            return values.Length == 0 ? null : values.GetValue((n - 1) % values.Length);
        }

        if (t == typeof(DateTime))
        {
            return new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddDays(n - 1);
        }

        if (t.IsPrimitive || t == typeof(decimal))
        {
            try
            {
                return Convert.ChangeType(n * 10 % 100, t, CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is InvalidCastException or OverflowException)
            {
                return null;
            }
        }

        return null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\bItemCount\s*=\s*(?<count>\d+)")]
    private static partial System.Text.RegularExpressions.Regex CountPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:[\w.]+:)?Binding(?:\s|$)")]
    private static partial System.Text.RegularExpressions.Regex BindingPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(?:ElementName|RelativeSource|Source)\s*=")]
    private static partial System.Text.RegularExpressions.Regex SourcePattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"\bConverter\s*=")]
    private static partial System.Text.RegularExpressions.Regex ConverterPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"\bPath\s*=\s*(?<path>[^,}\s]+)")]
    private static partial System.Text.RegularExpressions.Regex PathPattern();
}

/// <summary>The generated items: a list that names its items' properties (DataGrid's columns come from them).</summary>
internal sealed class SampleItemList(PropertyDescriptor[] properties) : List<SampleItem>, ITypedList
{
    public PropertyDescriptorCollection Properties { get; } = new(properties, readOnly: true);

    public PropertyDescriptorCollection GetItemProperties(PropertyDescriptor[]? listAccessors) => Properties;

    public string GetListName(PropertyDescriptor[]? listAccessors) => "SampleData";
}

/// <summary>A generated item: its properties are its type descriptor's, so bindings find them by name.</summary>
internal sealed class SampleItem(PropertyDescriptorCollection properties, object?[] values) : CustomTypeDescriptor
{
    internal object?[] Values { get; } = values;

    public override PropertyDescriptorCollection GetProperties() => properties;

    public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes) => properties;

    public override string GetClassName() => "SampleData";

    // A list without an item template shows the first text.
    public override string ToString() => Values.OfType<string>().FirstOrDefault() ?? "SampleData";
}

/// <summary>A property of the generated items.</summary>
internal sealed class SampleProperty(string name, Type type) : PropertyDescriptor(name, null)
{
    public override Type ComponentType => typeof(SampleItem);

    public override bool IsReadOnly => false;

    public override Type PropertyType => type;

    public override bool CanResetValue(object component) => false;

    public override object? GetValue(object? component) =>
        component is SampleItem item && Index(item) is int i ? item.Values[i] : null;

    public override void ResetValue(object component)
    {
    }

    public override void SetValue(object? component, object? value)
    {
        if (component is SampleItem item && Index(item) is int i)
        {
            item.Values[i] = value;
            OnValueChanged(item, EventArgs.Empty);
        }
    }

    public override bool ShouldSerializeValue(object component) => false;

    private int? Index(SampleItem item)
    {
        PropertyDescriptorCollection all = item.GetProperties();
        for (int i = 0; i < all.Count; i++)
        {
            if (ReferenceEquals(all[i], this))
            {
                return i;
            }
        }

        return null;
    }
}
