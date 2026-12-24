// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>
/// Turns designer changes into minimal text edits on a <see cref="XamlDocument"/>: only the characters that must
/// change are touched, new text follows the document's own conventions (quote style, attribute layout,
/// indentation, line endings), and hand-written XAML is never reformatted. Edits are against the given document's
/// text; apply them with <see cref="XamlDocument.Apply"/>.
/// </summary>
public static partial class XamlEditor
{
    /// <summary>Sets an attribute: replaces the value in place, or appends the attribute to the start tag.</summary>
    /// <param name="document">The document.</param>
    /// <param name="element">The element.</param>
    /// <param name="name">The qualified attribute name (for example <c>Width</c>, <c>Grid.Row</c>, <c>x:Name</c>).</param>
    /// <param name="value">The value (escaped here).</param>
    /// <returns>The edits.</returns>
    public static IReadOnlyList<SourceEdit> SetAttribute(XamlDocument document, XamlElement element, string name, string value)
    {
        if (element.Attribute(name) is { } existing)
        {
            string escaped = EscapeAttribute(value, existing.Quote);
            return document.Text.AsSpan(existing.ValueSpan.Start, existing.ValueSpan.Length).SequenceEqual(escaped)
                ? []
                : [new SourceEdit(existing.ValueSpan.Start, existing.ValueSpan.Length, escaped)];
        }

        char quote = element.Attributes.Count > 0 ? element.Attributes[0].Quote : '"';
        int insertAt = element.Attributes.Count > 0 ? element.Attributes[^1].Span.End : element.NameSpan.End;
        string separator = " ";
        if (element.Attributes.Count > 0 && ContainsNewline(document, element.Attributes[^1].LeadingWhitespace))
        {
            // One attribute per line: follow the layout.
            separator = document.LineEnding + IndentOf(document, element.Attributes[^1].NameSpan.Start);
        }

        return [new SourceEdit(insertAt, 0, $"{separator}{name}={quote}{EscapeAttribute(value, quote)}{quote}")];
    }

    /// <summary>
    /// Declares a namespace on an element: replaces the value of an existing declaration, else inserts it right after
    /// the element's last <c>xmlns</c> declaration, as Visual Studio does (beside the others, before Title, Width and
    /// the rest), following that declaration's layout; with no declaration it is appended as <see cref="SetAttribute"/> does.
    /// <c>mc:Ignorable</c> goes there too.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="element">The element.</param>
    /// <param name="name">The declaration's name (<c>xmlns:local</c>).</param>
    /// <param name="value">The namespace.</param>
    /// <returns>The edits.</returns>
    public static IReadOnlyList<SourceEdit> DeclareNamespace(XamlDocument document, XamlElement element, string name, string value)
    {
        XamlAttribute? last = element.Attributes.LastOrDefault(a => a.Name == "xmlns" || a.Name.StartsWith("xmlns:", StringComparison.Ordinal));
        if (element.Attribute(name) is not null || last is null)
        {
            return SetAttribute(document, element, name, value);
        }

        string separator = ContainsNewline(document, last.LeadingWhitespace)
            ? document.LineEnding + IndentOf(document, last.NameSpan.Start)
            : " ";
        return [new SourceEdit(last.Span.End, 0, $"{separator}{name}={last.Quote}{EscapeAttribute(value, last.Quote)}{last.Quote}")];
    }

    /// <summary>Removes an attribute and the whitespace before it (so a line of its own disappears).</summary>
    public static IReadOnlyList<SourceEdit> RemoveAttribute(XamlDocument document, XamlElement element, string name)
    {
        if (element.Attribute(name) is not { } attribute)
        {
            return [];
        }

        int start = attribute.LeadingWhitespace.Start;
        return [new SourceEdit(start, attribute.Span.End - start, string.Empty)];
    }

    /// <summary>Inserts element markup as the content child at <paramref name="index"/> of <paramref name="parent"/>.</summary>
    /// <param name="document">The document.</param>
    /// <param name="parent">The parent element.</param>
    /// <param name="index">
    /// The position among the parent's content children (child elements that are not property elements such as
    /// <c>Grid.RowDefinitions</c>); content always goes after the property elements that precede it.
    /// </param>
    /// <param name="markup">The new element's markup, without indentation; lines separated by <c>\n</c>.</param>
    public static IReadOnlyList<SourceEdit> InsertElement(XamlDocument document, XamlElement parent, int index, string markup)
    {
        XamlElement[] all = parent.Elements.ToArray();
        XamlElement[] children = all.Where(e => !e.IsPropertyElement).ToArray();
        if (index < 0 || index > children.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index), $"{parent.Name} has {children.Length} content children.");
        }

        string nl = document.LineEnding;
        string parentIndent = IndentOf(document, parent.StartTag.Start);
        string childIndent = all.Length > 0 && StartsLine(document, all[0].Span.Start)
            ? IndentOf(document, all[0].Span.Start)
            : parentIndent + IndentUnit(document);
        string text = Reindent(markup.Replace("\r\n", "\n", StringComparison.Ordinal), string.Empty, childIndent, nl);

        if (parent.IsEmpty)
        {
            // <Grid /> becomes <Grid>, the child, </Grid>.
            int contentEnd = parent.Attributes.Count > 0 ? parent.Attributes[^1].Span.End : parent.NameSpan.End;
            return [new SourceEdit(contentEnd, parent.StartTag.End - contentEnd, $">{nl}{childIndent}{text}{nl}{parentIndent}</{parent.Name}>")];
        }

        if (index < children.Length)
        {
            XamlElement before = children[index];
            return StartsLine(document, before.Span.Start)
                ? [new SourceEdit(before.Span.Start, 0, $"{text}{nl}{childIndent}")]
                : [new SourceEdit(before.Span.Start, 0, text)];
        }

        if (all.Length > 0)
        {
            // After the last child element (content or property element).
            return [new SourceEdit(all[^1].Span.End, 0, $"{nl}{childIndent}{text}")];
        }

        // No child elements yet: the content is empty, whitespace or comments (Phase 16r: kept, the child goes after them).
        int contentStart = parent.StartTag.End;
        int end = parent.EndTag!.Value.Start;
        string content = document.Text[contentStart..end];
        if (!string.IsNullOrWhiteSpace(WithoutComments(content)))
        {
            throw new InvalidOperationException($"{parent.Name} has text content; elements cannot be added to it.");
        }

        if (!string.IsNullOrWhiteSpace(content))
        {
            int after = contentStart + content.TrimEnd().Length;
            return [new SourceEdit(after, end - after, $"{nl}{childIndent}{text}{nl}{parentIndent}")];
        }

        return [new SourceEdit(contentStart, end - contentStart, $"{nl}{childIndent}{text}{nl}{parentIndent}")];
    }

    /// <summary>
    /// Whether an element's content is text (Phase 16r): no child elements, and content that is not only whitespace, as
    /// in <c>&lt;TextBlock&gt;Hello&lt;/TextBlock&gt;</c> or <c>&lt;Button&gt;OK&lt;/Button&gt;</c>.
    /// </summary>
    public static bool HasTextContent(XamlDocument document, XamlElement element)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(element);
        return TextContent(document, element) is not null;
    }

    /// <summary>
    /// An element's text content (<see cref="HasTextContent"/>) with its entities decoded and the whitespace around it
    /// trimmed, or null when its content is not text.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="element">The element.</param>
    public static string? TextContentOf(XamlDocument document, XamlElement element)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(element);
        return TextContent(document, element) is { } span ? System.Net.WebUtility.HtmlDecode(document.Text.Substring(span.Start, span.Length)) : null;
    }

    // The text content's span, from its first to its last character that is not whitespace, or null.
    private static TextSpan? TextContent(XamlDocument document, XamlElement element)
    {
        if (element.IsEmpty || element.EndTag is not { } end || element.Elements.Any())
        {
            return null;
        }

        int start = element.StartTag.End;
        string content = document.Text[start..end.Start];
        if (string.IsNullOrWhiteSpace(WithoutComments(content)))
        {
            return null; // only comments (and whitespace): no text
        }

        int first = content.Length - content.TrimStart().Length;
        int last = content.TrimEnd().Length;
        return last <= first ? null : new TextSpan(start + first, last - first);
    }

    /// <summary>
    /// Wraps an element's text content in a new element (Phase 16r): <c>&lt;TextBlock&gt;Hello&lt;/TextBlock&gt;</c>
    /// becomes <c>&lt;TextBlock&gt;&lt;Run&gt;Hello&lt;/Run&gt;&lt;/TextBlock&gt;</c>. The text stays as written (entities,
    /// inner whitespace); the whitespace around it stays outside.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="element">An element whose content is text (<see cref="HasTextContent"/>).</param>
    /// <param name="wrapper">The new element's name, with its prefix (<c>Run</c>).</param>
    public static IReadOnlyList<SourceEdit> WrapTextContent(XamlDocument document, XamlElement element, string wrapper)
    {
        ArgumentException.ThrowIfNullOrEmpty(wrapper);
        TextSpan text = TextContent(document, element) ?? throw new InvalidOperationException($"{element.Name} has no text content.");
        return [new SourceEdit(text.End, 0, $"</{wrapper}>"), new SourceEdit(text.Start, 0, $"<{wrapper}>")];
    }

    /// <summary>
    /// Removes an element's text content (Phase 16r: a drop that replaces a ContentControl's text), keeping the tags and
    /// any comments in it.
    /// </summary>
    public static IReadOnlyList<SourceEdit> RemoveTextContent(XamlDocument document, XamlElement element)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(element);
        if (TextContent(document, element) is null)
        {
            return [];
        }

        int start = element.StartTag.End;
        int end = element.EndTag!.Value.Start;
        string comments = string.Concat(Comments().Matches(document.Text[start..end]).Select(m => m.Value));
        return [new SourceEdit(start, end - start, comments)];
    }

    // Content without its comments (<!-- … -->): comments are not text content.
    private static string WithoutComments(string content) => Comments().Replace(content, string.Empty);

    [System.Text.RegularExpressions.GeneratedRegex("<!--.*?-->", System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex Comments();

    /// <summary>
    /// Inserts markup right after an element, with nothing between them (Phase 16r): inline content such as a Run and
    /// a Hyperlink, where whitespace would show as a space.
    /// </summary>
    public static IReadOnlyList<SourceEdit> InsertAfter(XamlDocument document, XamlElement sibling, string markup)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(sibling);
        ArgumentNullException.ThrowIfNull(markup);
        string indent = IndentOf(document, sibling.Span.Start);
        return [new SourceEdit(sibling.Span.End, 0, Reindent(markup.Replace("\r\n", "\n", StringComparison.Ordinal), string.Empty, indent, document.LineEnding).TrimStart())];
    }

    /// <summary>
    /// Renames an element (Phase 16e): only the name in its start tag and in its end tag change; attributes, content and
    /// formatting stay as written.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="element">The element.</param>
    /// <param name="name">The new qualified name (for example <c>DataGridCheckBoxColumn</c> or <c>local:Badge</c>).</param>
    /// <returns>The edits.</returns>
    public static IReadOnlyList<SourceEdit> RenameElement(XamlDocument document, XamlElement element, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(element);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name == element.Name)
        {
            return [];
        }

        var edits = new List<SourceEdit> { new(element.NameSpan.Start, element.NameSpan.Length, name) };
        if (element.EndTag is { } end)
        {
            // </Name>: no whitespace may stand between "</" and the name.
            edits.Add(new SourceEdit(end.Start + 2, element.Name.Length, name));
        }

        return edits;
    }

    /// <summary>Removes an element; when it is alone on its lines, the lines go too.</summary>
    public static IReadOnlyList<SourceEdit> RemoveElement(XamlDocument document, XamlElement element)
    {
        if (element.Parent is null)
        {
            throw new InvalidOperationException("The root element cannot be removed.");
        }

        TextSpan span = WholeLines(document, element.Span);
        return [new SourceEdit(span.Start, span.Length, string.Empty)];
    }

    /// <summary>Moves an element to a new parent and position, keeping its text and re-indenting it.</summary>
    public static IReadOnlyList<SourceEdit> MoveElement(XamlDocument document, XamlElement element, XamlElement newParent, int index)
    {
        for (XamlElement? e = newParent; e is not null; e = e.Parent)
        {
            if (e == element)
            {
                throw new InvalidOperationException("An element cannot be moved into itself.");
            }
        }

        // Within the same parent, the index counts the other content children (the element is removed first).
        XamlElement[] siblings = newParent.Elements.Where(e => e != element && !e.IsPropertyElement).ToArray();
        string oldIndent = IndentOf(document, element.Span.Start);
        string markup = Reindent(document.Text.Substring(element.Span.Start, element.Span.Length).Replace("\r\n", "\n", StringComparison.Ordinal), oldIndent, string.Empty, "\n");

        IReadOnlyList<SourceEdit> insert;
        if (newParent == element.Parent)
        {
            // Insert relative to the remaining siblings, then remove the original.
            int targetIndex = Math.Clamp(index, 0, siblings.Length);
            XamlElement[] content = newParent.Elements.Where(e => !e.IsPropertyElement).ToArray();
            int originalIndex = Array.IndexOf(content, element);
            if (targetIndex == originalIndex)
            {
                return [];
            }

            int positionAmongAll = targetIndex >= originalIndex ? targetIndex + 1 : targetIndex;
            insert = InsertElement(document, newParent, positionAmongAll, markup);
        }
        else
        {
            insert = InsertElement(document, newParent, Math.Clamp(index, 0, siblings.Length), markup);
        }

        TextSpan removal = WholeLines(document, element.Span);
        return [.. insert, new SourceEdit(removal.Start, removal.Length, string.Empty)];
    }

    /// <summary>Escapes a value for an attribute delimited by <paramref name="quote"/>.</summary>
    public static string EscapeAttribute(string value, char quote)
    {
        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            builder.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '"' when quote == '"' => "&quot;",
                '\'' when quote == '\'' => "&apos;",
                '\n' => "&#10;",
                '\r' => "&#13;",
                '\t' => "&#9;",
                _ => c.ToString(),
            });
        }

        return builder.ToString();
    }

    /// <summary>Gets the indentation unit the document uses (the smallest step between nested elements).</summary>
    public static string IndentUnit(XamlDocument document)
    {
        string? best = null;
        foreach (XamlElement element in document.WrittenElements)
        {
            if (element.Parent is not { } parent || !StartsLine(document, element.Span.Start) || !StartsLine(document, parent.Span.Start))
            {
                continue;
            }

            string child = IndentOf(document, element.Span.Start);
            string outer = IndentOf(document, parent.Span.Start);
            if (child.Length > outer.Length && child.StartsWith(outer, StringComparison.Ordinal))
            {
                string step = child[outer.Length..];
                if (best is null || step.Length < best.Length)
                {
                    best = step;
                }
            }
        }

        return best ?? "    ";
    }

    private static string Reindent(string markup, string oldIndent, string newIndent, string lineEnding)
    {
        string[] lines = markup.Split('\n');
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            if (oldIndent.Length > 0 && line.StartsWith(oldIndent, StringComparison.Ordinal))
            {
                line = line[oldIndent.Length..];
            }

            lines[i] = line.Length == 0 ? line : newIndent + line;
        }

        return string.Join(lineEnding, lines);
    }

    // Extends a span to whole lines when only whitespace surrounds it on its first and last line.
    private static TextSpan WholeLines(XamlDocument document, TextSpan span)
    {
        string text = document.Text;
        int lineStart = span.Start;
        while (lineStart > 0 && text[lineStart - 1] is ' ' or '\t')
        {
            lineStart--;
        }

        int lineEnd = span.End;
        while (lineEnd < text.Length && text[lineEnd] is ' ' or '\t')
        {
            lineEnd++;
        }

        bool startsLine = lineStart == 0 || text[lineStart - 1] == '\n';
        bool endsLine = lineEnd == text.Length || text[lineEnd] is '\r' or '\n';
        if (!startsLine || !endsLine)
        {
            return span;
        }

        // Remove the line break before the element, so the following text keeps its own indentation.
        int start = lineStart;
        if (start > 0 && text[start - 1] == '\n')
        {
            start--;
            if (start > 0 && text[start - 1] == '\r')
            {
                start--;
            }
        }

        return TextSpan.FromBounds(start, lineEnd);
    }

    private static bool StartsLine(XamlDocument document, int offset)
    {
        int i = offset;
        while (i > 0 && document.Text[i - 1] is ' ' or '\t')
        {
            i--;
        }

        return i == 0 || document.Text[i - 1] == '\n';
    }

    private static string IndentOf(XamlDocument document, int offset)
    {
        int lineStart = document.Text.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1;
        if (offset == 0)
        {
            lineStart = 0;
        }

        int end = lineStart;
        while (end < document.Text.Length && document.Text[end] is ' ' or '\t')
        {
            end++;
        }

        return document.Text[lineStart..end];
    }

    private static bool ContainsNewline(XamlDocument document, TextSpan span) =>
        document.Text.AsSpan(span.Start, span.Length).Contains('\n');
}
