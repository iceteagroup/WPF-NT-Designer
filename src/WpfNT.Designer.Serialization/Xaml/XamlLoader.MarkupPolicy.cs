// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Xaml;
using System.Xaml.Schema;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>
/// What markup alone may run in the designer. Opening a XAML file must not start a process or touch files: the
/// designer does not create objects of system types that reach the machine (processes, files, reflection, the network,
/// the registry) nor call their methods through <c>x:FactoryMethod</c> or an <c>ObjectDataProvider</c>, whatever the
/// project. With the project's code disabled no factory method or ObjectDataProvider runs at all. Refused elements show
/// as placeholders that say why; a loose XAML file (a merged dictionary's Source) with such markup does not load.
/// </summary>
public static partial class XamlLoader
{
    // Namespaces whose types reach the machine or load code.
    private static readonly string[] RiskyNamespaces =
    [
        "System.Diagnostics", "System.IO", "System.Reflection", "System.Runtime", "System.Net", "System.Security",
        "System.Threading", "System.CodeDom", "System.Xaml", "System.Resources", "System.Data",
        "System.Management", "System.ServiceProcess", "System.Web", "Microsoft.Win32", "Microsoft.CSharp", "Microsoft.VisualBasic",
    ];

    private static readonly HashSet<Type> RiskyTypes =
    [
        typeof(Activator), typeof(AppDomain), typeof(Environment), typeof(Console), typeof(GC), typeof(Type), typeof(AppContext),
        typeof(System.Windows.Markup.XamlReader), typeof(System.Windows.Markup.XamlWriter),
    ];

    /// <summary>
    /// Gets or sets whether the project's code is disabled ("Disable project code"): markup then calls no method at all,
    /// no <c>x:FactoryMethod</c> and no <c>ObjectDataProvider</c>. Set by the surface host when it starts.
    /// </summary>
    public static bool ProjectCodeDisabled { get; set; }

    /// <summary>A place in a XAML text where markup would run code the designer does not run, and why.</summary>
    /// <param name="Line">The line of the element (1-based).</param>
    /// <param name="Column">The column of the element (1-based).</param>
    /// <param name="Message">Why it is not run, for people.</param>
    public sealed record MarkupRefusal(int Line, int Column, string Message);

    /// <summary>Whether markup may create objects of a type or call its methods in the designer.</summary>
    /// <param name="type">The type.</param>
    public static bool IsRiskyType(Type type)
    {
        if (typeof(System.Windows.Markup.MarkupExtension).IsAssignableFrom(type))
        {
            return false; // x:Type, x:Static, x:Reference and the like: markup itself
        }

        for (Type? t = type; t is not null; t = t.DeclaringType)
        {
            if (RiskyTypes.Contains(t))
            {
                return true;
            }
        }

        string ns = type.Namespace ?? string.Empty;
        return RiskyNamespaces.Any(r => ns == r || ns.StartsWith(r + ".", StringComparison.Ordinal));
    }

    /// <summary>The places in a XAML text where markup would run code the designer does not run (see the class).</summary>
    /// <param name="text">The XAML.</param>
    /// <param name="path">The file, for the project's clr-namespaces; null when it has none.</param>
    public static IReadOnlyList<MarkupRefusal> RefusedMarkup(string text, string? path)
    {
        var refusals = new List<MarkupRefusal>();
        XamlSchemaContext schema = System.Windows.Markup.XamlReader.GetWpfSchemaContext();
        var prefixes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        // The objects open in the node stream: type, position, and for an ObjectDataProvider its ObjectType's name.
        var objects = new Stack<(XamlType? Type, int Line, int Column)>();
        var members = new Stack<XamlMember?>();
        try
        {
            using var textReader = new StringReader(text);
            using var reader = new XamlXmlReader(textReader, schema, new XamlXmlReaderSettings { ProvideLineInfo = true, LocalAssembly = LocalAssemblyFor(path) });
            var lineInfo = (IXamlLineInfo)reader;
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XamlNodeType.NamespaceDeclaration when reader.Namespace is { } declaration:
                        if (!prefixes.TryGetValue(declaration.Prefix ?? string.Empty, out HashSet<string>? namespaces))
                        {
                            prefixes[declaration.Prefix ?? string.Empty] = namespaces = new HashSet<string>(StringComparer.Ordinal);
                        }

                        namespaces.Add(declaration.Namespace);
                        break;

                    case XamlNodeType.StartObject:
                        (int line, int column) = lineInfo.HasLineInfo ? (lineInfo.LineNumber, lineInfo.LinePosition) : (1, 1);
                        objects.Push((reader.Type, line, column));
                        if (reader.Type?.UnderlyingType is { } created && IsRiskyType(created))
                        {
                            refusals.Add(new MarkupRefusal(line, column, $"The designer does not create a {created.FullName} from markup: it could run code on this machine."));
                        }
                        else if (ProjectCodeDisabled && reader.Type?.UnderlyingType == typeof(System.Windows.Data.ObjectDataProvider))
                        {
                            refusals.Add(new MarkupRefusal(line, column, "The ObjectDataProvider does not run while project code is disabled."));
                        }

                        break;

                    case XamlNodeType.GetObject:
                        objects.Push((null, 0, 0));
                        break;

                    case XamlNodeType.EndObject:
                        if (objects.Count > 0)
                        {
                            objects.Pop();
                        }

                        break;

                    case XamlNodeType.StartMember:
                        members.Push(reader.Member);
                        break;

                    case XamlNodeType.EndMember:
                        if (members.Count > 0)
                        {
                            members.Pop();
                        }

                        break;

                    case XamlNodeType.Value when reader.Value is string value && members.TryPeek(out XamlMember? member) && objects.TryPeek(out var owner):
                        if (member == XamlLanguage.FactoryMethod)
                        {
                            Type? declaring = value.LastIndexOf('.') is int dot and > 0
                                ? Resolve(schema, prefixes, value[..dot])
                                : owner.Type?.UnderlyingType;
                            if (ProjectCodeDisabled)
                            {
                                refusals.Add(new MarkupRefusal(owner.Line, owner.Column, $"x:FactoryMethod=\"{value}\" is not called while project code is disabled."));
                            }
                            else if (declaring is not null && IsRiskyType(declaring))
                            {
                                refusals.Add(new MarkupRefusal(owner.Line, owner.Column, $"The designer does not call {declaring.FullName}.{value[(value.LastIndexOf('.') + 1)..]} from markup (x:FactoryMethod): it could run code on this machine."));
                            }
                        }
                        else if (OwnerOfTypeName(objects, members) is { } provider && Resolve(schema, prefixes, value) is { } named && IsRiskyType(named))
                        {
                            refusals.Add(new MarkupRefusal(provider.Line, provider.Column, $"The designer does not run an ObjectDataProvider on {named.FullName}: it could run code on this machine."));
                        }

                        break;
                }
            }
        }
        catch (Exception e) when (e is XamlException or System.Xml.XmlException or InvalidOperationException or ArgumentException or NotSupportedException or IOException)
        {
            // Markup that does not read: the load reports it, and nothing past the problem is created.
        }

        return refusals.DistinctBy(r => (r.Line, r.Column)).ToArray();
    }

    // The ObjectDataProvider whose ObjectType a value names: the value of ObjectType itself, or of the x:Type in it.
    private static (XamlType? Type, int Line, int Column)? OwnerOfTypeName(Stack<(XamlType? Type, int Line, int Column)> objects, Stack<XamlMember?> members)
    {
        (XamlType? Type, int Line, int Column)[] open = [.. objects];
        XamlMember?[] path = [.. members];
        if (open.Length >= 1 && path.Length >= 1 && path[0]?.Name == "ObjectType" && IsProvider(open[0].Type))
        {
            return open[0];
        }

        return open.Length >= 2 && path.Length >= 2 && open[0].Type?.UnderlyingType == typeof(System.Windows.Markup.TypeExtension)
            && path[1]?.Name == "ObjectType" && IsProvider(open[1].Type)
            ? open[1]
            : null;

        static bool IsProvider(XamlType? type) => type?.UnderlyingType == typeof(System.Windows.Data.ObjectDataProvider);
    }

    // A type named in markup ("prefix:Name" or "Name"), by any namespace its prefix was declared with.
    private static Type? Resolve(XamlSchemaContext schema, Dictionary<string, HashSet<string>> prefixes, string qualified)
    {
        int colon = qualified.IndexOf(':', StringComparison.Ordinal);
        string prefix = colon < 0 ? string.Empty : qualified[..colon].Trim();
        string name = (colon < 0 ? qualified : qualified[(colon + 1)..]).Trim();
        if (!prefixes.TryGetValue(prefix, out HashSet<string>? namespaces))
        {
            return null;
        }

        Type? found = null;
        foreach (string ns in namespaces)
        {
            try
            {
                if (schema.GetXamlType(new XamlTypeName(ns, name))?.UnderlyingType is { } type)
                {
                    if (IsRiskyType(type))
                    {
                        return type;
                    }

                    found ??= type;
                }
            }
            catch (Exception e) when (e is XamlException or ArgumentException or IOException or BadImageFormatException)
            {
                // Not a type here.
            }
        }

        return found;
    }

    /// <summary>The message of a loose XAML file that is not loaded because of its markup, or null.</summary>
    private static string? RefusedFile(string text, string path) =>
        RefusedMarkup(text, path) is [{ } first, ..]
            ? $"{Path.GetFileName(path)} is not loaded: line {first.Line}: {first.Message}"
            : null;
}
