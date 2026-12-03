// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.RegularExpressions;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.Editing;

/// <summary>A resource defined in a dictionary: its key (an implicit style's TargetType as written) and element.</summary>
/// <param name="Key">The key.</param>
/// <param name="Element">The resource's element.</param>
/// <param name="IsImplicit">Whether it is a style without x:Key.</param>
internal sealed record ResourceDefinition(string Key, XamlElement Element, bool IsImplicit);

/// <summary>A reference to a key: the key's characters inside an attribute value, and the element the attribute is on.</summary>
/// <param name="Element">The element whose attribute refers to the key.</param>
/// <param name="Start">The key's offset in the text.</param>
/// <param name="Length">The key's length.</param>
internal sealed record ResourceReference(XamlElement Element, int Start, int Length);

/// <summary>A resource's definition: the file it is in (full path) and its element's index there.</summary>
/// <param name="Path">The file.</param>
/// <param name="Index">The element's index.</param>
internal readonly record struct DefinitionId(string Path, int Index);

/// <summary>
/// The files of a document's resource scope as they are (or would be after an edit): the document, the dictionaries
/// merged anywhere in it, the application (App.xaml) and its dictionaries, by full path. It answers which definition a
/// reference finds, as WPF looks it up: up the reference's own document, each element's dictionary and then the
/// dictionaries merged into it (the last merged first), and at the end the application's.
/// </summary>
/// <param name="Documents">The files by full path (case-insensitive).</param>
/// <param name="ApplicationPath">App.xaml's full path, or null.</param>
/// <param name="ResolveSource">The file a merged dictionary's Source names, from the file it is written in.</param>
internal sealed record ResourceWorld(IReadOnlyDictionary<string, XamlDocument> Documents, string? ApplicationPath, Func<string, string, string?> ResolveSource)
{
    /// <summary>Gets a file of the scope, or null.</summary>
    public XamlDocument? Get(string path) => Documents.TryGetValue(path, out XamlDocument? d) ? d : null;

    /// <summary>The same scope with some files changed.</summary>
    public ResourceWorld With(IEnumerable<(string Path, XamlDocument Document)> changes)
    {
        var documents = new Dictionary<string, XamlDocument>(Documents, StringComparer.OrdinalIgnoreCase);
        foreach ((string path, XamlDocument document) in changes)
        {
            documents[path] = document;
        }

        return this with { Documents = documents };
    }

    /// <summary>The keyed definition a reference to <paramref name="key"/> on an element of a file finds, or null.</summary>
    public DefinitionId? Find(string path, XamlElement from, string key)
    {
        var visited = new HashSet<string>(WpfNT.Designer.Serialization.Xaml.PathRules.Comparer) { path };
        for (XamlElement? e = from; e is not null; e = ResourcePanel.ObjectParent(e))
        {
            if (ResourcePanel.Dictionary(e) is { } dictionary && Search(path, dictionary, key, visited) is { } found)
            {
                return found;
            }
        }

        if (ApplicationPath is { } app && !string.Equals(app, path, WpfNT.Designer.Serialization.Xaml.PathRules.Comparison) && visited.Add(app)
            && Get(app) is { } application && ResourcePanel.Dictionary(application.Root) is { } appDictionary)
        {
            return Search(app, appDictionary, key, visited);
        }

        return null;
    }

    /// <summary>Every reference in the scope's files that finds a definition.</summary>
    public IEnumerable<(string Path, ResourceReference Reference)> ReferencesTo(DefinitionId definition, string key) =>
        Documents.SelectMany(d => ResourcePanel.References(d.Value, key).Where(r => Find(d.Key, r.Element, key) == definition).Select(r => (d.Key, r)));

    private DefinitionId? Search(string path, XamlElement dictionary, string key, HashSet<string> visited)
    {
        if (ResourcePanel.Entries(dictionary).FirstOrDefault(d => !d.IsImplicit && d.Key == key) is { } entry)
        {
            return new DefinitionId(path, entry.Element.Index);
        }

        foreach (string source in ResourcePanel.MergedSources(dictionary).Reverse())
        {
            if (ResolveSource(path, source) is { } file && visited.Add(file) && Get(file) is { } merged
                && ResourcePanel.Dictionary(merged.Root) is { } mergedDictionary && Search(file, mergedDictionary, key, visited) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}

/// <summary>
/// The Resources panel's reading of XAML text (Phase 16s): which elements hold resources, what they define, which
/// dictionaries they merge, and where <c>{StaticResource}</c> and <c>{DynamicResource}</c> refer to a key. All of it
/// works on the source text, so every file of a scope (this document, App.xaml, resource dictionaries) reads alike and
/// edits are minimal spans.
/// </summary>
internal static partial class ResourcePanel
{
    public const string XamlLanguage = "http://schemas.microsoft.com/winfx/2006/xaml";

    private const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly HashSet<string> TextTypes = new(StringComparer.Ordinal)
    {
        "String", "Double", "Single", "Int16", "Int32", "Int64", "Byte", "Decimal", "Boolean", "Char", "Thickness",
        "CornerRadius", "FontFamily", "FontWeight", "FontStyle", "Visibility", "GridLength", "Point", "Size", "Rect",
    };

    /// <summary>The XML namespace a prefix means at an element (the empty prefix is the default namespace).</summary>
    public static string? NamespaceOf(XamlElement element, string prefix)
    {
        string name = prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix;
        for (XamlElement? e = element; e is not null; e = e.Parent)
        {
            if (e.Attribute(name) is { } a)
            {
                return a.Value;
            }
        }

        return null;
    }

    /// <summary>The element's x:Key attribute, whatever the XAML namespace's prefix.</summary>
    public static XamlAttribute? KeyAttribute(XamlElement entry) =>
        entry.Attributes.FirstOrDefault(a => a.Name.IndexOf(':', StringComparison.Ordinal) is int colon and > 0 && a.Name[(colon + 1)..] == "Key"
            && !a.Name.StartsWith("xmlns", StringComparison.Ordinal) && NamespaceOf(entry, a.Name[..colon]) == XamlLanguage);

    /// <summary>The prefix of the XAML namespace at an element (x), or null when it is not declared.</summary>
    public static string? XamlPrefix(XamlElement element)
    {
        for (XamlElement? e = element; e is not null; e = e.Parent)
        {
            if (e.Attributes.FirstOrDefault(a => a.Name.StartsWith("xmlns:", StringComparison.Ordinal) && a.Value == XamlLanguage) is { } a)
            {
                return a.Name["xmlns:".Length..];
            }
        }

        return null;
    }

    /// <summary>
    /// How WPF's names are written at an element (Phase 16r): the empty string when WPF's namespace is the default
    /// there (or no prefix declares it), else its prefix and a colon (<c>wpf:</c>), for the markup the panel writes.
    /// </summary>
    public static string WpfQualifier(XamlElement element)
    {
        if (NamespaceOf(element, string.Empty) == Presentation)
        {
            return string.Empty;
        }

        for (XamlElement? e = element; e is not null; e = e.Parent)
        {
            foreach (XamlAttribute a in e.Attributes.Where(a => a.Name.StartsWith("xmlns:", StringComparison.Ordinal) && a.Value == Presentation))
            {
                string prefix = a.Name["xmlns:".Length..];
                if (NamespaceOf(element, prefix) == Presentation)
                {
                    return prefix + ":";
                }
            }
        }

        return string.Empty;
    }

    /// <summary>The element that is or holds an element's resource dictionary, or null when it has none.</summary>
    /// <remarks>
    /// A ResourceDictionary is its own; any other element's is its <c>X.Resources</c> property element, or the single
    /// ResourceDictionary written in it.
    /// </remarks>
    public static XamlElement? Dictionary(XamlElement owner)
    {
        if (owner.LocalName == "ResourceDictionary" && !owner.IsPropertyElement)
        {
            return owner;
        }

        XamlElement? holder = owner.Elements.FirstOrDefault(c => c.IsPropertyElement && c.LocalName == owner.LocalName + ".Resources")
            ?? owner.Elements.FirstOrDefault(c => c.IsPropertyElement && c.LocalName.EndsWith(".Resources", StringComparison.Ordinal));
        if (holder is null)
        {
            return null;
        }

        XamlElement[] content = [.. holder.Elements.Where(e => !e.IsPropertyElement)];
        return content is [{ LocalName: "ResourceDictionary" } dictionary] ? dictionary : holder;
    }

    /// <summary>The resources a dictionary defines, in source order: keyed ones and implicit styles.</summary>
    public static IEnumerable<ResourceDefinition> Entries(XamlElement dictionary)
    {
        foreach (XamlElement entry in dictionary.Elements.Where(e => !e.IsPropertyElement))
        {
            if (KeyAttribute(entry) is { } key)
            {
                yield return new ResourceDefinition(key.Value, entry, false);
            }
            else if (entry.LocalName == "Style" && entry.Attribute("TargetType")?.Value is { Length: > 0 } target)
            {
                yield return new ResourceDefinition(target, entry, true);
            }
        }
    }

    /// <summary>The Source of each ResourceDictionary merged into a dictionary, as written.</summary>
    public static IEnumerable<string> MergedSources(XamlElement dictionary) =>
        dictionary.Elements.Where(e => e.IsPropertyElement && e.LocalName.EndsWith(".MergedDictionaries", StringComparison.Ordinal))
            .SelectMany(m => m.Elements)
            .Where(e => e.LocalName == "ResourceDictionary" && e.Attribute("Source")?.Value.Trim() is { Length: > 0 })
            .Select(e => e.Attribute("Source")!.Value.Trim());

    /// <summary>The nearest object element above an element (property elements are skipped).</summary>
    public static XamlElement? ObjectParent(XamlElement e)
    {
        XamlElement? p = e.Parent;
        while (p is not null && p.IsPropertyElement)
        {
            p = p.Parent;
        }

        return p;
    }

    /// <summary>
    /// The preview of a resource: a colour as written (SolidColorBrush, Color), a gradient brush's markup, the text of a
    /// value written as text (strings, numbers, thicknesses), or only the type.
    /// </summary>
    public static (string Kind, string? Preview) PreviewOf(XamlDocument document, XamlElement entry)
    {
        switch (entry.LocalName)
        {
            case "SolidColorBrush":
                string? color = entry.Attribute("Color")?.Value
                    ?? (entry.Elements.FirstOrDefault(e => e.LocalName == "SolidColorBrush.Color") is { } property ? TextOf(document, property) : null);
                return color is { Length: > 0 } ? ("color", color.Trim()) : ("type", null);
            case "Color":
                return TextOf(document, entry) is { Length: > 0 } text ? ("color", text) : ("type", null);
            case "LinearGradientBrush" or "RadialGradientBrush":
                return ("gradient", document.Text.Substring(entry.Span.Start, entry.Span.Length));
            default:
                if (TextTypes.Contains(entry.LocalName) && !entry.Elements.Any() && TextOf(document, entry) is { } value)
                {
                    return ("text", value.Length > 80 ? value[..80] + "…" : value);
                }

                return ("type", null);
        }
    }

    /// <summary>The text content of an element (trimmed), or null when it is empty or has child elements.</summary>
    public static string? TextOf(XamlDocument document, XamlElement element)
    {
        if (element.IsEmpty || element.EndTag is not { } end || element.Elements.Any())
        {
            return element.IsEmpty ? string.Empty : null;
        }

        return System.Net.WebUtility.HtmlDecode(document.Text[element.StartTag.End..end.Start]).Trim();
    }

    /// <summary>Whether a text can be a key written in StaticResource markup and in an attribute.</summary>
    public static bool IsValidKey(string key) =>
        key.Length > 0 && !key.Any(c => char.IsWhiteSpace(c) || c is '{' or '}' or ',' or '=' or '"' or '\'' or '<' or '>' or '&');

    /// <summary>
    /// Every place a key is referred to in a document: <c>{StaticResource key}</c> and <c>{DynamicResource key}</c> in
    /// attribute values (nested ones too, as in a binding's Converter, and with <c>ResourceKey=</c>), and the
    /// <c>ResourceKey</c> of <c>&lt;StaticResource/&gt;</c> and <c>&lt;DynamicResource/&gt;</c> elements.
    /// </summary>
    public static IEnumerable<ResourceReference> References(XamlDocument document, string key)
    {
        foreach (XamlElement e in document.Elements)
        {
            bool elementForm = e.LocalName is "StaticResource" or "DynamicResource";
            foreach (XamlAttribute a in e.Attributes)
            {
                if (a.Name.StartsWith("xmlns", StringComparison.Ordinal))
                {
                    continue;
                }

                string raw = document.Text.Substring(a.ValueSpan.Start, a.ValueSpan.Length);
                if (elementForm && a.Name == "ResourceKey" && raw.Trim() == key)
                {
                    yield return new ResourceReference(e, a.ValueSpan.Start + raw.IndexOf(key, StringComparison.Ordinal), key.Length);
                    continue;
                }

                // No markup, or an escaped literal ("{}{StaticResource k}" is that text, not a reference).
                if (!raw.Contains('{', StringComparison.Ordinal) || raw.TrimStart().StartsWith("{}", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (Match m in Reference().Matches(raw))
                {
                    Group k = m.Groups["key"];
                    if (k.Value == key)
                    {
                        yield return new ResourceReference(e, a.ValueSpan.Start + k.Index, k.Length);
                    }
                }
            }
        }
    }

    /// <summary>Replaces each reference's key with <paramref name="newKey"/> (one edit per reference, nothing else).</summary>
    public static XamlDocument Rename(XamlDocument document, IEnumerable<ResourceReference> references, string newKey) =>
        document.Apply([.. references.OrderBy(r => r.Start).Select(r => new SourceEdit(r.Start, r.Length, newKey))]);

    // {StaticResource key}, {DynamicResource key}, {x:StaticResource ResourceKey=key}; the key ends at a space, comma or brace.
    [GeneratedRegex(@"\{\s*(?:\w+:)?(?:StaticResource|DynamicResource)\s+(?:ResourceKey\s*=\s*)?(?<key>[^\s{},=]+)\s*[},]", RegexOptions.CultureInvariant)]
    private static partial Regex Reference();
}
