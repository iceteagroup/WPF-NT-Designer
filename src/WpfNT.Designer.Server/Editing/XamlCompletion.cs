// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.RegularExpressions;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Editing;

/// <summary>Where the caret is, for completion: after <c>&lt;</c>, after <c>&lt;/</c>, at an attribute name, in a value, or elsewhere.</summary>
internal enum CompletionPlace
{
    None,
    Element,
    ClosingTag,
    Attribute,
    Value,
}

/// <summary>An element open at the caret (or the start tag the caret is in): its name as written, its xmlns declarations, its x:Key, and the resource keys it defines.</summary>
internal sealed class OpenElement(string name)
{
    public string Name { get; } = name;

    public Dictionary<string, string> Namespaces { get; } = new(StringComparer.Ordinal);

    public List<string> Attributes { get; } = [];

    public string? Key { get; set; }

    /// <summary>Gets the keys of the resources in this element's <c>Resources</c> written before the caret.</summary>
    public List<string> ResourceKeys { get; } = [];

    /// <summary>Gets a value indicating whether this is a property element (<c>Grid.Resources</c>).</summary>
    public bool IsPropertyElement => LocalName(Name).Contains('.', StringComparison.Ordinal);

    public static string LocalName(string name) => name[(name.IndexOf(':', StringComparison.Ordinal) + 1)..];

    public static string Prefix(string name) => name.IndexOf(':', StringComparison.Ordinal) is int colon and >= 0 ? name[..colon] : string.Empty;
}

/// <summary>The completion context at an offset (from <see cref="XamlCompletion.Analyze"/>).</summary>
internal sealed record CompletionContext(CompletionPlace Place, int ReplaceStart, int Offset, IReadOnlyList<OpenElement> Open, OpenElement? Tag = null, string? Attribute = null, int ValueStart = -1, int TokenEnd = -1)
{
    public static readonly CompletionContext Nothing = new(CompletionPlace.None, 0, 0, []);

    /// <summary>Gets where the name at the caret ends (it can go on after the caret: <c>&lt;/Gr|id&gt;</c>).</summary>
    public int End => TokenEnd < 0 ? Offset : TokenEnd;

    /// <summary>Gets the parent of the tag the caret is in (or of what is typed after <c>&lt;</c>), if any.</summary>
    public OpenElement? Parent => Open.Count > 0 ? Open[^1] : null;

    /// <summary>The XAML namespace of a prefix in scope at the caret, or null.</summary>
    public string? NamespaceOf(string prefix)
    {
        if (Tag is not null && Tag.Namespaces.TryGetValue(prefix, out string? own))
        {
            return own;
        }

        for (int i = Open.Count - 1; i >= 0; i--)
        {
            if (Open[i].Namespaces.TryGetValue(prefix, out string? ns))
            {
                return ns;
            }
        }

        return prefix.Length == 0 ? XamlCompletion.Presentation : null;
    }

    /// <summary>The prefixes in scope at the caret, nearest declaration first.</summary>
    public IEnumerable<KeyValuePair<string, string>> Prefixes()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<OpenElement> scopes = Tag is null ? Open.Reverse() : Open.Reverse().Prepend(Tag);
        foreach (OpenElement e in scopes)
        {
            foreach (KeyValuePair<string, string> pair in e.Namespaces)
            {
                if (seen.Add(pair.Key))
                {
                    yield return pair;
                }
            }
        }
    }

    /// <summary>The keys of the resources in scope at the caret (written before it), nearest first.</summary>
    public IEnumerable<string> ResourceKeys() => Open.Reverse().SelectMany(e => e.ResourceKeys).Distinct(StringComparer.Ordinal);
}

/// <summary>
/// XAML completion (Phase 16f): a tolerant scan of the text up to the caret (half-typed XAML does not parse)
/// finds the context; element names come from the toolbox, closing tags, directives, markup extensions and resource
/// keys from the text, and attributes and values from the types (the surface host's <see cref="HostCompletionQuery"/>).
/// </summary>
internal static partial class XamlCompletion
{
    public const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    public const string Language = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] Extensions = ["Binding", "DynamicResource", "RelativeSource", "StaticResource", "TemplateBinding"];
    private static readonly string[] LanguageExtensions = ["Null", "Static", "Type"];

    /// <summary>Finds the completion context at an offset of the text.</summary>
    public static CompletionContext Analyze(string text, int offset)
    {
        ArgumentNullException.ThrowIfNull(text);
        offset = Math.Clamp(offset, 0, text.Length);
        var open = new List<OpenElement>();
        int i = 0;
        while (i < offset)
        {
            if (Skip(text, ref i, "<!--", "-->") || Skip(text, ref i, "<![CDATA[", "]]>") || Skip(text, ref i, "<?", "?>") || Skip(text, ref i, "<!", ">"))
            {
                if (i > offset)
                {
                    return CompletionContext.Nothing;
                }

                continue;
            }

            if (text[i] != '<')
            {
                int next = text.IndexOf('<', i);
                if (next < 0 || next >= offset)
                {
                    return CompletionContext.Nothing;
                }

                i = next;
                continue;
            }

            if (i + 1 < text.Length && text[i + 1] == '/')
            {
                int nameStart = i + 2;
                int nameEnd = NameEnd(text, nameStart);
                if (offset <= nameEnd)
                {
                    return new CompletionContext(CompletionPlace.ClosingTag, nameStart, offset, open, TokenEnd: nameEnd);
                }

                int close = text.IndexOf('>', nameEnd);
                if (close < 0 || close >= offset)
                {
                    return CompletionContext.Nothing;
                }

                string closed = text[nameStart..nameEnd];
                int at = open.FindLastIndex(e => e.Name == closed);
                if (at >= 0)
                {
                    open.RemoveRange(at, open.Count - at);
                }

                i = close + 1;
                continue;
            }

            int start = i + 1;
            int end = NameEnd(text, start);
            if (offset <= end)
            {
                return new CompletionContext(CompletionPlace.Element, start, offset, open, TokenEnd: end);
            }

            var tag = new OpenElement(text[start..end]);
            i = end;
            for (;;)
            {
                int before = i;
                while (i < offset && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                if (i >= offset)
                {
                    // At the caret: after a space the next attribute starts; right after a name or value nothing does.
                    return i > before ? new CompletionContext(CompletionPlace.Attribute, offset, offset, open, RestOfTag(text, offset, tag)) : CompletionContext.Nothing;
                }

                if (text[i] == '>' || string.CompareOrdinal(text, i, "/>", 0, 2) == 0)
                {
                    bool selfClosing = text[i] == '/';
                    i += selfClosing ? 2 : 1;
                    Close(open, tag, selfClosing);
                    break;
                }

                if (text[i] == '<')
                {
                    // An unfinished tag before another one: drop it.
                    break;
                }

                int nameEnd = NameEnd(text, i);
                if (nameEnd == i)
                {
                    i++;
                    continue;
                }

                if (offset <= nameEnd)
                {
                    return new CompletionContext(CompletionPlace.Attribute, i, offset, open, RestOfTag(text, nameEnd, tag), TokenEnd: nameEnd);
                }

                string attribute = text[i..nameEnd];
                tag.Attributes.Add(attribute);
                i = nameEnd;
                while (i < offset && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                if (i >= offset)
                {
                    return CompletionContext.Nothing;
                }

                if (text[i] != '=')
                {
                    continue;
                }

                i++;
                while (i < offset && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                if (i >= offset)
                {
                    return CompletionContext.Nothing;
                }

                if (text[i] is not ('"' or '\''))
                {
                    continue;
                }

                char quote = text[i];
                int valueEnd = text.IndexOf(quote, i + 1);
                if (valueEnd < 0 || valueEnd >= offset)
                {
                    return new CompletionContext(CompletionPlace.Value, i + 1, offset, open, tag, attribute, i + 1);
                }

                string value = text[(i + 1)..valueEnd];
                if (attribute == "xmlns" || attribute.StartsWith("xmlns:", StringComparison.Ordinal))
                {
                    tag.Namespaces[attribute == "xmlns" ? string.Empty : attribute[6..]] = value;
                }
                else if (OpenElement.LocalName(attribute) == "Key")
                {
                    tag.Key = value;
                }

                i = valueEnd + 1;
            }
        }

        return CompletionContext.Nothing;
    }

    /// <summary>The items at a context: element names from the toolbox, closing tags, directives and markup extensions, resource keys, and the host's answers about types.</summary>
    /// <param name="context">The context.</param>
    /// <param name="text">The text.</param>
    /// <param name="toolbox">The document's toolbox (built-in, project and chosen controls).</param>
    /// <param name="ask">Asks the surface host about types.</param>
    /// <param name="wholeName">Whether a name the caret is inside is replaced whole (an explicit request); a closing tag's always is.</param>
    public static async Task<XamlCompleteResult> CompleteAsync(CompletionContext context, string text, IEnumerable<Toolbox.Item> toolbox, Func<HostCompletionQuery, Task<HostCompletion[]>> ask, bool wholeName = false)
    {
        int replaceStart = context.ReplaceStart;
        // Typing replaces what is before the caret (Hello <|world stays world); Ctrl+Space and </ the whole name.
        int replaceEnd = wholeName || context.Place == CompletionPlace.ClosingTag ? context.End : context.Offset;
        IEnumerable<CompletionItem> items = [];
        switch (context.Place)
        {
            case CompletionPlace.Element:
                items = Elements(context, toolbox);
                break;
            case CompletionPlace.ClosingTag when context.Parent is { } parent:
                items = [new CompletionItem { Kind = CompletionItemKind.ClosingTag, Label = parent.Name, InsertText = parent.Name + (Next(text, replaceEnd) == '>' ? string.Empty : ">") }];
                break;
            case CompletionPlace.Attribute when context.Tag is { IsPropertyElement: false } tag && TypeOf(context, tag.Name) is { } type:
                OpenElement? owner = context.Parent is { IsPropertyElement: false } p ? p : null;
                (string Namespace, string Name)? parentType = owner is null ? null : TypeOf(context, owner.Name);
                HostCompletion[] members = await ask(new HostCompletionQuery(false, type.Namespace, type.Name, parentType?.Namespace, parentType?.Name));
                // A name replaced in front of its = keeps the value that follows.
                int after = replaceEnd;
                while (after < text.Length && char.IsWhiteSpace(text[after]))
                {
                    after++;
                }

                items = Attributes(context, tag, members, Next(text, after) == '=');
                break;
            case CompletionPlace.Value when context.Tag is { } tag && context.Attribute is { } attribute:
                string value = text[context.ValueStart..context.Offset];
                if (value.StartsWith('{'))
                {
                    (replaceStart, items) = Markup(context, text, value);
                    replaceEnd = context.Offset;
                }
                else if (!value.Contains('{', StringComparison.Ordinal) && TypeOf(context, tag.Name) is { } elementType)
                {
                    items = await Values(context, elementType, attribute, ask);
                }

                break;
        }

        CompletionItem[] list = [.. items];
        return new XamlCompleteResult { Items = list, ReplaceStart = list.Length == 0 ? context.Offset : replaceStart, ReplaceLength = list.Length == 0 ? 0 : replaceEnd - replaceStart };
    }

    private static IEnumerable<CompletionItem> Elements(CompletionContext context, IEnumerable<Toolbox.Item> toolbox)
    {
        var prefixes = context.Prefixes().ToList();
        var labels = new SortedDictionary<string, CompletionItem>(StringComparer.OrdinalIgnoreCase);
        foreach (Toolbox.Item item in toolbox)
        {
            (string ns, string name) = TypeOfItem(item);
            // Only under a prefix the document declares (as Visual Studio lists them); the default namespace first.
            foreach (KeyValuePair<string, string> prefix in prefixes.OrderBy(p => p.Key.Length))
            {
                if (SameNamespace(prefix.Value, ns))
                {
                    string label = prefix.Key.Length == 0 ? name : $"{prefix.Key}:{name}";
                    labels.TryAdd(label, new CompletionItem { Kind = CompletionItemKind.Element, Label = label, InsertText = label, Detail = item.Origin?.FullName ?? Toolbox.BuiltInOrigin(name)?.FullName });
                    break;
                }
            }
        }

        return labels.Values;
    }

    private static IEnumerable<CompletionItem> Attributes(CompletionContext context, OpenElement tag, HostCompletion[] members, bool nameOnly)
    {
        var present = new HashSet<string>(tag.Attributes, StringComparer.Ordinal);
        var items = new SortedDictionary<string, CompletionItem>(StringComparer.OrdinalIgnoreCase);
        void Add(CompletionItemKind kind, string label)
        {
            if (!present.Contains(label))
            {
                items.TryAdd(label, nameOnly
                    ? new CompletionItem { Kind = kind, Label = label, InsertText = label }
                    : new CompletionItem { Kind = kind, Label = label, InsertText = label + "=\"\"", CaretOffset = label.Length + 2 });
            }
        }

        foreach (HostCompletion member in members)
        {
            switch (member.Kind)
            {
                case "property":
                    Add(CompletionItemKind.Property, member.Name);
                    break;
                case "event":
                    Add(CompletionItemKind.Event, member.Name);
                    break;
                case "attached" when member.OwnerNamespace is not null && member.OwnerName is not null && PrefixOf(context, member.OwnerNamespace) is { } prefix:
                    Add(CompletionItemKind.AttachedProperty, $"{(prefix.Length == 0 ? string.Empty : prefix + ":")}{member.OwnerName}.{member.Name}");
                    break;
            }
        }

        if (PrefixOf(context, Language) is { Length: > 0 } x)
        {
            Add(CompletionItemKind.Directive, $"{x}:Name");
            if (InResources(context))
            {
                Add(CompletionItemKind.Directive, $"{x}:Key");
            }

            if (context.Open.Count == 0)
            {
                Add(CompletionItemKind.Directive, $"{x}:Class");
            }
        }

        return items.Values;
    }

    private static async Task<IEnumerable<CompletionItem>> Values(CompletionContext context, (string Namespace, string Name) element, string attribute, Func<HostCompletionQuery, Task<HostCompletion[]>> ask)
    {
        string local = OpenElement.LocalName(attribute);
        string prefix = OpenElement.Prefix(attribute);
        HostCompletionQuery query;
        int dot = local.LastIndexOf('.');
        if (dot > 0)
        {
            string? ns = context.NamespaceOf(prefix);
            if (ns is null)
            {
                return [];
            }

            query = new HostCompletionQuery(true, element.Namespace, element.Name, OwnerNamespace: ns, OwnerName: local[..dot], Property: local[(dot + 1)..]);
        }
        else if (prefix.Length == 0)
        {
            query = new HostCompletionQuery(true, element.Namespace, element.Name, Property: local);
        }
        else
        {
            return [];
        }

        return (await ask(query)).Where(v => v.Kind == "value").Select(v => new CompletionItem { Kind = CompletionItemKind.Value, Label = v.Name, InsertText = v.Name });
    }

    private static (int ReplaceStart, IEnumerable<CompletionItem> Items) Markup(CompletionContext context, string text, string value)
    {
        // The innermost extension at the caret: {Binding Path, Converter={StaticResource |}.
        int brace = value.LastIndexOf('{');
        string inner = value[brace..];
        int innerStart = context.ValueStart + brace;
        if (ResourceReference().Match(inner) is { Success: true } reference)
        {
            // The rest of the value may close the extension already ({StaticResource Ac|cent}).
            int rest = context.Offset;
            while (rest < text.Length && text[rest] is not ('"' or '\'' or '<' or '}'))
            {
                rest++;
            }

            string close = rest < text.Length && text[rest] == '}' ? string.Empty : "}";
            return (innerStart + reference.Groups["key"].Index, context.ResourceKeys().Order(StringComparer.OrdinalIgnoreCase)
                .Select(k => new CompletionItem { Kind = CompletionItemKind.Resource, Label = k, InsertText = k + close }));
        }

        if (ExtensionName().IsMatch(inner))
        {
            string? x = PrefixOf(context, Language);
            IEnumerable<string> names = x is { Length: > 0 } ? Extensions.Concat(LanguageExtensions.Select(n => $"{x}:{n}")) : Extensions;
            return (innerStart + 1, names.Order(StringComparer.OrdinalIgnoreCase).Select(n => new CompletionItem { Kind = CompletionItemKind.MarkupExtension, Label = n, InsertText = n }));
        }

        return (context.Offset, []);
    }

    [GeneratedRegex(@"^\{\s*(?:StaticResource|DynamicResource)\s+(?<key>[^\s}]*)$")]
    private static partial Regex ResourceReference();

    [GeneratedRegex(@"^\{[\w:]*$")]
    private static partial Regex ExtensionName();

    // Inside a Resources property element, or a ResourceDictionary.
    private static bool InResources(CompletionContext context) =>
        context.Parent is { } parent && (OpenElement.LocalName(parent.Name).EndsWith(".Resources", StringComparison.Ordinal) || OpenElement.LocalName(parent.Name) == "ResourceDictionary");

    // An element finished (> or />): open it, and give its x:Key to the element whose resources it is in.
    private static void Close(List<OpenElement> open, OpenElement tag, bool selfClosing)
    {
        if (tag.Key is not null && open.Count > 0)
        {
            int at = open.Count - 1;
            if (OpenElement.LocalName(open[at].Name) == "ResourceDictionary" && at > 0 && OpenElement.LocalName(open[at - 1].Name).EndsWith(".Resources", StringComparison.Ordinal))
            {
                at--;
            }

            if (OpenElement.LocalName(open[at].Name).EndsWith(".Resources", StringComparison.Ordinal))
            {
                if (at > 0)
                {
                    open[at - 1].ResourceKeys.Add(tag.Key);
                }
            }
            else if (OpenElement.LocalName(open[at].Name) == "ResourceDictionary")
            {
                open[at].ResourceKeys.Add(tag.Key);
            }
        }

        if (!selfClosing)
        {
            open.Add(tag);
        }
    }

    private static (string Namespace, string Name)? TypeOf(CompletionContext context, string name)
    {
        string? ns = context.NamespaceOf(OpenElement.Prefix(name));
        return ns is null ? null : (ns, OpenElement.LocalName(name));
    }

    private static (string Namespace, string Name) TypeOfItem(Toolbox.Item item)
    {
        // project:Assembly:Namespace.Type (the project's controls and chosen controls of referenced assemblies).
        if (item.Id.StartsWith(Toolbox.ProjectPrefix, StringComparison.Ordinal))
        {
            string[] parts = item.Id[Toolbox.ProjectPrefix.Length..].Split(':', 2);
            if (parts.Length == 2 && parts[1].LastIndexOf('.') is int dot and > 0)
            {
                return ($"clr-namespace:{parts[1][..dot]};assembly={parts[0]}", parts[1][(dot + 1)..]);
            }
        }

        return (item.TypeNamespace ?? Presentation, item.TypeName[(item.TypeName.LastIndexOf('.') + 1)..]);
    }

    private static string? PrefixOf(CompletionContext context, string ns) =>
        context.Prefixes().Where(p => SameNamespace(p.Value, ns)).OrderBy(p => p.Key.Length).Select(p => p.Key).FirstOrDefault()
        ?? (ns == Presentation && context.NamespaceOf(string.Empty) == Presentation ? string.Empty : null);

    // A declared namespace and a type's: equal, or the same CLR namespace where the declaration leaves out the assembly
    // (the project's own).
    private static bool SameNamespace(string declared, string ns)
    {
        if (string.Equals(declared, ns, StringComparison.Ordinal))
        {
            return true;
        }

        (string? declaredClr, string? declaredAssembly) = Clr(declared);
        (string? clr, string? assembly) = Clr(ns);
        return declaredClr is not null && declaredClr == clr && (declaredAssembly is null || declaredAssembly == assembly);
    }

    private static (string? Namespace, string? Assembly) Clr(string ns)
    {
        if (!ns.StartsWith("clr-namespace:", StringComparison.Ordinal))
        {
            return (null, null);
        }

        string[] parts = ns["clr-namespace:".Length..].Split(';');
        string? assembly = parts.Skip(1).Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("assembly=", StringComparison.Ordinal))?["assembly=".Length..];
        return (parts[0].Trim(), string.IsNullOrEmpty(assembly) ? null : assembly);
    }

    // The attributes of the tag after the caret, so they are not offered again.
    private static OpenElement RestOfTag(string text, int from, OpenElement tag)
    {
        int i = from;
        while (i < text.Length && text[i] is not ('>' or '<'))
        {
            if (text[i] is '"' or '\'')
            {
                int close = text.IndexOf(text[i], i + 1);
                i = close < 0 ? text.Length : close + 1;
                continue;
            }

            int nameEnd = NameEnd(text, i);
            if (nameEnd > i)
            {
                tag.Attributes.Add(text[i..nameEnd]);
                i = nameEnd;
                continue;
            }

            i++;
        }

        return tag;
    }

    private static char Next(string text, int offset) => offset < text.Length ? text[offset] : '\0';

    private static int NameEnd(string text, int start)
    {
        int i = start;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or ':' or '.' or '-'))
        {
            i++;
        }

        return i;
    }

    // Skips a comment, CDATA, processing instruction or declaration starting at i (to past its end, or past the text).
    private static bool Skip(string text, ref int i, string open, string close)
    {
        if (string.CompareOrdinal(text, i, open, 0, open.Length) != 0)
        {
            return false;
        }

        int end = text.IndexOf(close, i + open.Length, StringComparison.Ordinal);
        i = end < 0 ? int.MaxValue : end + close.Length;
        return true;
    }
}
