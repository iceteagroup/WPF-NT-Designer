// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Windows;
using System.Xaml;
using System.Xaml.Schema;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Model;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// The type side of XAML completion (Phase 16f), answered in the surface host, which has the project's code: the
/// attributes an element type takes (settable properties and events), the attached properties its parent's type owns,
/// and the standard values of a property. Types come by XAML namespace and name, as the text writes them.
/// </summary>
internal static class HostCompletions
{
    private const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    /// <summary>Answers a completion question; an unknown type answers nothing.</summary>
    public static HostCompletion[] Answer(HostCompletionQuery query)
    {
        try
        {
            return Members(query);
        }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException or TypeLoadException or MissingMemberException or NotSupportedException)
        {
            // A project type whose members cannot be read (a missing dependency): nothing to offer.
            return [];
        }
    }

    private static HostCompletion[] Members(HostCompletionQuery query)
    {
        XamlSchemaContext schema = System.Windows.Markup.XamlReader.GetWpfSchemaContext();
        Type? element = Resolve(schema, query.ElementNamespace, query.ElementName);
        if (query.Values)
        {
            Type? owner = query.OwnerName is null ? null : Resolve(schema, query.OwnerNamespace ?? Presentation, query.OwnerName);
            Type? type = query.Property is null ? null
                : query.OwnerName is not null ? (owner is null ? null : AttachedType(owner, query.Property))
                : element?.GetProperties(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(p => p.Name == query.Property)?.PropertyType;
            return type is null ? [] : [.. Values(type).Select(v => new HostCompletion("value", v))];
        }

        var items = new List<HostCompletion>();
        if (element is not null)
        {
            items.AddRange(element.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.SetMethod is { IsPublic: true })
                .Select(p => p.Name)
                .Distinct(StringComparer.Ordinal)
                .Select(name => new HostCompletion("property", name)));
            items.AddRange(element.GetEvents(BindingFlags.Public | BindingFlags.Instance)
                .Select(e => e.Name)
                .Distinct(StringComparer.Ordinal)
                .Select(name => new HostCompletion("event", name)));
        }

        Type? parent = query.ParentName is null ? null : Resolve(schema, query.ParentNamespace ?? Presentation, query.ParentName);
        for (Type? t = parent; t is not null && t != typeof(FrameworkElement) && typeof(FrameworkElement).IsAssignableFrom(t); t = t.BaseType)
        {
            string? ns = NamespaceOf(schema, t);
            if (ns is null)
            {
                continue;
            }

            items.AddRange(AttachedOf(t).Select(name => new HostCompletion("attached", name, ns, t.Name)));
        }

        return [.. items];
    }

    private static Type? Resolve(XamlSchemaContext schema, string ns, string name)
    {
        try
        {
            return schema.GetXamlType(new XamlTypeName(ns, name))?.UnderlyingType;
        }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException or TypeLoadException or XamlSchemaException)
        {
            return null;
        }
    }

    // The XAML namespace a type is written in: WPF's own for the framework's types, else its clr-namespace.
    private static string? NamespaceOf(XamlSchemaContext schema, Type type)
    {
        IList<string>? namespaces = schema.GetXamlType(type)?.GetXamlNamespaces();
        if (namespaces is null || namespaces.Count == 0)
        {
            return null;
        }

        return namespaces.Contains(Presentation) ? Presentation : namespaces[0];
    }

    // The attached properties a type declares itself: a public static Set{Name} with a {Name}Property field.
    private static IEnumerable<string> AttachedOf(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.Name.Length > 3 && m.Name.StartsWith("Set", StringComparison.Ordinal) && m.GetParameters().Length == 2
                && type.GetField(m.Name[3..] + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)?.FieldType == typeof(DependencyProperty))
            .Select(m => m.Name[3..])
            .Distinct(StringComparer.Ordinal);

    private static Type? AttachedType(Type owner, string name)
    {
        for (Type? t = owner; t is not null; t = t.BaseType)
        {
            if (t.GetMethod("Get" + name, BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly) is { } getter && getter.GetParameters().Length == 1)
            {
                return getter.ReturnType;
            }
        }

        return null;
    }

    // The property grid's standard values (enumerations, booleans, fonts, cursors), and the named brushes and colours.
    private static IEnumerable<string> Values(Type type)
    {
        if (PropertyGrid.StandardValues(type) is { } values)
        {
            return values;
        }

        Type t = Nullable.GetUnderlyingType(type) ?? type;
        if (typeof(System.Windows.Media.Brush).IsAssignableFrom(t) || t == typeof(System.Windows.Media.Color))
        {
            return typeof(System.Windows.Media.Colors).GetProperties(BindingFlags.Public | BindingFlags.Static).Select(p => p.Name).Order(StringComparer.Ordinal);
        }

        return [];
    }
}
