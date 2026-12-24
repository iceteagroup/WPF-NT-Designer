// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>
/// A named element that the document's root inherits from the XAML of its base class (visual inheritance). An element of
/// the document with the same name stands for it and changes it.
/// </summary>
/// <param name="Name">The element's name (<c>x:Name</c>) in the base class.</param>
/// <param name="TypeName">The element name that stands for its type in the document (<c>Button</c>, <c>local:Badge</c>).</param>
/// <param name="NamespaceUri">The XAML namespace of the type.</param>
/// <param name="IsReadOnly">Whether the base class keeps the element private: it is shown, but the document cannot change it.</param>
/// <param name="DeclaringClass">The class whose XAML has the element.</param>
public sealed record InheritedElement(string Name, string TypeName, string NamespaceUri, bool IsReadOnly, string DeclaringClass)
{
    /// <summary>Gets the prefix declaration an element of this type needs because the document has none, or null.</summary>
    public string? Declaration { get; init; }
}

/// <summary>
/// Inherited elements that the document does not mention yet. They are not in its text, but the designer lists, selects and
/// edits them like any other. There are two views of such a document, with the same element indexes:
/// <list type="bullet">
/// <item><see cref="XamlDocument.WithInherited"/>: the text as it is, with an entry without text for each of them after the last element (the server);</item>
/// <item><see cref="Extend"/>: the text with an element without properties for each of them at the end of the root (the
/// surface host, whose model edits text). <see cref="Reduce"/> takes out those that an edit left without properties.</item>
/// </list>
/// </summary>
public static class InheritedElements
{
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>The name of an element in the name scope of the document's root, or null.</summary>
    /// <param name="element">The element.</param>
    public static string? NameOf(XamlElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.IsPropertyElement)
        {
            return null;
        }

        string? name = element.Attributes.FirstOrDefault(IsName(element))?.Value;
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        // Names in a template or style belong to that template.
        for (XamlElement? p = element.Parent; p is not null; p = p.Parent)
        {
            if (p.LocalName is "Style" || p.LocalName.EndsWith("Template", StringComparison.Ordinal) && !p.IsPropertyElement)
            {
                return null;
            }
        }

        return name;
    }

    /// <summary>The document with an element at the end of the root for each inherited one it does not mention.</summary>
    /// <param name="document">The document as it is saved.</param>
    /// <param name="inherited">The inherited elements, in the order of the base class.</param>
    /// <returns>The extended document (the same one when nothing is missing).</returns>
    public static XamlDocument Extend(XamlDocument document, IReadOnlyList<InheritedElement> inherited)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(inherited);
        InheritedElement[] missing = Missing(document.WrittenElements, inherited);
        if (missing.Length == 0)
        {
            return inherited.Count == 0 ? document : document.WithInherited(inherited);
        }

        var added = new StringBuilder();
        string separator = Separator(document);
        foreach (InheritedElement element in missing)
        {
            added.Append(separator).Append(Markup(document, element));
        }

        XamlElement root = document.Root;
        SourceEdit edit;
        if (root.EndTag is { } end)
        {
            // After the last content, before the whitespace in front of the end tag.
            int at = root.Children is [.., XamlText { IsWhitespace: true } last] ? last.Span.Start : end.Start;
            edit = new SourceEdit(at, 0, added.ToString());
        }
        else
        {
            TextSpan close = EmptyClose(document);
            edit = new SourceEdit(close.Start, close.Length, $">{added}{document.LineEnding}</{root.Name}>");
        }

        return document.Apply([edit]).WithInherited(inherited);
    }

    /// <summary>
    /// Takes out of an edited extended document the inherited elements that have no properties: those the document does
    /// not mention, and those whose last property an edit reset.
    /// </summary>
    /// <param name="saved">The document as it was saved before the edit.</param>
    /// <param name="edited">The extended document's text after the edit.</param>
    /// <returns>The document to save, and the index in it of each element of the edited text.</returns>
    public static (XamlDocument Document, int[] Indexes) Reduce(XamlDocument saved, string edited)
    {
        ArgumentNullException.ThrowIfNull(saved);
        IReadOnlyList<InheritedElement> inherited = saved.Inherited;
        XamlDocument text = XamlDocument.Parse(edited);
        var known = inherited.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);

        // What the user wrote stays, even without properties.
        var written = saved.WrittenElements.Where(IsPlain).Select(NameOf).OfType<string>().ToHashSet(StringComparer.Ordinal);
        string separator = Separator(saved);
        var removed = new HashSet<int>();
        var edits = new List<SourceEdit>();
        foreach (XamlElement element in text.Root.Elements)
        {
            if (NameOf(element) is not { } name || !known.Contains(name) || written.Contains(name) || !IsPlain(element))
            {
                continue;
            }

            int start = element.Span.Start;
            if (start >= separator.Length && string.CompareOrdinal(edited, start - separator.Length, separator, 0, separator.Length) == 0)
            {
                start -= separator.Length;
            }

            removed.Add(element.Index);
            edits.Add(new SourceEdit(start, element.Span.End - start, string.Empty));
        }

        XamlDocument result = saved.Apply([new SourceEdit(0, saved.Text.Length, text.Apply(edits).Text)]);
        if (saved.Root.IsEmpty && result.Root.EndTag is { } end && result.Root.Children.All(c => c is XamlText { IsWhitespace: true }))
        {
            // Nothing is left in the root: written as it was.
            TextSpan close = EmptyClose(saved);
            int at = result.Root.StartTag.End - 1;
            result = result.Apply([new SourceEdit(at, end.End - at, saved.Text.Substring(close.Start, close.Length))]);
        }

        var byName = result.Elements.Where(e => NameOf(e) is { } n && known.Contains(n)).GroupBy(e => NameOf(e)!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Index, StringComparer.Ordinal);
        int before = 0;
        int[] indexes = new int[text.WrittenElements.Count];
        for (int i = 0; i < indexes.Length; i++)
        {
            if (removed.Contains(i))
            {
                indexes[i] = byName[NameOf(text.WrittenElements[i])!];
                before++;
            }
            else
            {
                indexes[i] = i - before;
            }
        }

        return (result, indexes);
    }

    /// <summary>The markup that stands for an inherited element without changing it.</summary>
    internal static string Markup(XamlDocument document, InheritedElement element)
    {
        string? prefix = XamlPrefix(document.Root);
        return $"<{element.TypeName}{(element.Declaration is null ? string.Empty : " " + element.Declaration)} {(prefix is null ? "Name" : prefix + ":Name")}=\"{element.Name}\" />";
    }

    /// <summary>The inherited elements that no written element stands for, in order.</summary>
    internal static InheritedElement[] Missing(IReadOnlyList<XamlElement> written, IReadOnlyList<InheritedElement> inherited)
    {
        if (inherited.Count == 0)
        {
            return [];
        }

        var names = written.Select(NameOf).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return [.. inherited.Where(i => !names.Contains(i.Name))];
    }

    /// <summary>The entry of an inherited element that has no text: at the end of the root, without a length.</summary>
    internal static XamlElement Entry(XamlDocument document, InheritedElement element, int index)
    {
        XamlElement root = document.Root;
        int at = root.EndTag is { } end ? end.Start : EmptyClose(document).Start;
        var none = new TextSpan(at, 0);
        string? prefix = XamlPrefix(root);
        var name = new XamlAttribute(prefix is null ? "Name" : prefix + ":Name", none, none, '"', element.Name, none);
        return new XamlElement(none, element.TypeName, none, none, null, isEmpty: true, [name], [], index)
        {
            Parent = root,
            NamespaceUri = element.NamespaceUri,
            IsUnwritten = true,
        };
    }

    // An element with only its name.
    private static bool IsPlain(XamlElement element) =>
        element.Children.All(c => c is XamlText { IsWhitespace: true })
        && element.Attributes.All(a => IsName(element)(a) || a.Name.StartsWith("xmlns", StringComparison.Ordinal));

    private static Func<XamlAttribute, bool> IsName(XamlElement element) => a =>
        a.Name == "Name" || (a.Name.EndsWith(":Name", StringComparison.Ordinal) && Resolve(element, a.Name[..^5]) == XamlNamespace);

    private static string? Resolve(XamlElement element, string prefix)
    {
        for (XamlElement? e = element; e is not null; e = e.Parent)
        {
            if (e.Attribute("xmlns:" + prefix) is { } a)
            {
                return a.Value;
            }
        }

        return null;
    }

    private static string? XamlPrefix(XamlElement root) =>
        root.Attributes.FirstOrDefault(a => a.Name.StartsWith("xmlns:", StringComparison.Ordinal) && a.Value == XamlNamespace)?.Name["xmlns:".Length..];

    // The line break and indentation in front of an element added to the root.
    private static string Separator(XamlDocument document) => document.LineEnding + XamlEditor.IndentUnit(document);

    // "/>" of an empty root, with the whitespace in front of it.
    private static TextSpan EmptyClose(XamlDocument document)
    {
        int end = document.Root.StartTag.End;
        int start = end - 2;
        while (char.IsWhiteSpace(document.Text[start - 1]))
        {
            start--;
        }

        return TextSpan.FromBounds(start, end);
    }
}
