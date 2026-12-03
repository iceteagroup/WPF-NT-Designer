// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Text;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>
/// A lossless XML parser for XAML: it records the span of every token instead of normalizing anything, so the
/// document can be edited with minimal text edits. <c>XmlReader</c> loses whitespace, quote styles and spans.
/// Supports elements, attributes, text, entities, comments, CDATA, processing instructions and a DOCTYPE without
/// an internal subset.
/// </summary>
internal sealed class XamlParser
{
    private readonly string text;
    private readonly List<XamlElement> elements = [];
    private int pos;

    private XamlParser(string text) => this.text = text;

    public static (IReadOnlyList<XamlNode> Nodes, XamlElement Root, IReadOnlyList<XamlElement> Elements) Parse(string text)
    {
        var parser = new XamlParser(text);
        var nodes = new List<XamlNode>();
        XamlElement? root = null;
        if (text.Length > 0 && text[0] == '﻿')
        {
            throw parser.Error("The text starts with a byte order mark; decode it with XamlDocument.Load.", 0);
        }

        while (parser.pos < text.Length)
        {
            if (parser.Peek('<'))
            {
                if (parser.Peek("<!--"))
                {
                    nodes.Add(parser.ParseMarkup("<!--", "-->", XamlMarkupKind.Comment));
                }
                else if (parser.Peek("<?"))
                {
                    nodes.Add(parser.ParseMarkup("<?", "?>", XamlMarkupKind.ProcessingInstruction));
                }
                else if (parser.Peek("<!DOCTYPE"))
                {
                    if (root is not null)
                    {
                        throw parser.Error("DOCTYPE after the root element.", parser.pos);
                    }

                    nodes.Add(parser.ParseMarkup("<!DOCTYPE", ">", XamlMarkupKind.DocType));
                }
                else
                {
                    if (root is not null)
                    {
                        throw parser.Error("A document has exactly one root element.", parser.pos);
                    }

                    root = parser.ParseElement(new Dictionary<string, string> { ["xml"] = "http://www.w3.org/XML/1998/namespace" });
                    nodes.Add(root);
                }
            }
            else
            {
                int start = parser.pos;
                parser.pos = text.IndexOf('<', start) is int next and >= 0 ? next : text.Length;
                var whitespace = new XamlText(TextSpan.FromBounds(start, parser.pos), text[start..parser.pos]);
                if (!whitespace.IsWhitespace)
                {
                    throw parser.Error("Text outside the root element.", start);
                }

                nodes.Add(whitespace);
            }
        }

        if (root is null)
        {
            throw parser.Error("The document has no root element.", text.Length);
        }

        return (nodes, root, parser.elements);
    }

    private XamlElement ParseElement(IReadOnlyDictionary<string, string> scope)
    {
        int start = pos;
        Expect('<');
        TextSpan nameSpan = ParseName();
        string name = text.Substring(nameSpan.Start, nameSpan.Length);
        int index = elements.Count;
        elements.Add(null!); // reserve the document-order slot; filled below

        var attributes = new List<XamlAttribute>();
        bool isEmpty;
        while (true)
        {
            int wsStart = pos;
            SkipWhitespace();
            if (Peek("/>"))
            {
                pos += 2;
                isEmpty = true;
                break;
            }

            if (Peek('>'))
            {
                pos++;
                isEmpty = false;
                break;
            }

            if (pos == wsStart)
            {
                throw Error("Expected whitespace, '>' or '/>'.", pos);
            }

            attributes.Add(ParseAttribute(TextSpan.FromBounds(wsStart, pos)));
        }

        TextSpan startTag = TextSpan.FromBounds(start, pos);
        Dictionary<string, string> inner = new(scope);
        foreach (XamlAttribute a in attributes)
        {
            if (a.Name == "xmlns")
            {
                inner[string.Empty] = a.Value;
            }
            else if (a.Name.StartsWith("xmlns:", StringComparison.Ordinal))
            {
                inner[a.Name[6..]] = a.Value;
            }

            if (attributes.Count(b => b.Name == a.Name) > 1)
            {
                throw Error($"Duplicate attribute '{a.Name}'.", a.NameSpan.Start);
            }
        }

        var children = new List<XamlNode>();
        TextSpan? endTag = null;
        if (!isEmpty)
        {
            while (true)
            {
                if (pos >= text.Length)
                {
                    throw Error($"Element '{name}' is not closed.", start);
                }

                if (Peek("</"))
                {
                    int endStart = pos;
                    pos += 2;
                    TextSpan endName = ParseName();
                    if (text.AsSpan(endName.Start, endName.Length).SequenceEqual(name) is false)
                    {
                        throw Error($"End tag '{text.Substring(endName.Start, endName.Length)}' does not match '{name}'.", endStart);
                    }

                    SkipWhitespace();
                    Expect('>');
                    endTag = TextSpan.FromBounds(endStart, pos);
                    break;
                }

                if (Peek("<!--"))
                {
                    children.Add(ParseMarkup("<!--", "-->", XamlMarkupKind.Comment));
                }
                else if (Peek("<![CDATA["))
                {
                    children.Add(ParseMarkup("<![CDATA[", "]]>", XamlMarkupKind.CData));
                }
                else if (Peek("<?"))
                {
                    children.Add(ParseMarkup("<?", "?>", XamlMarkupKind.ProcessingInstruction));
                }
                else if (Peek('<'))
                {
                    children.Add(ParseElement(inner));
                }
                else
                {
                    int textStart = pos;
                    int next = text.IndexOf('<', pos);
                    pos = next < 0 ? text.Length : next;
                    children.Add(new XamlText(TextSpan.FromBounds(textStart, pos), Decode(textStart, pos)));
                }
            }
        }

        var element = new XamlElement(TextSpan.FromBounds(start, pos), name, nameSpan, startTag, endTag, isEmpty, attributes, children, index);
        element.NamespaceUri = inner.TryGetValue(element.Prefix, out string? uri) ? uri : null;
        foreach (XamlNode child in children)
        {
            child.Parent = element;
        }

        elements[index] = element;
        return element;
    }

    private XamlAttribute ParseAttribute(TextSpan leadingWhitespace)
    {
        TextSpan nameSpan = ParseName();
        SkipWhitespace();
        Expect('=');
        SkipWhitespace();
        if (pos >= text.Length || (text[pos] != '"' && text[pos] != '\''))
        {
            throw Error("Expected a quoted attribute value.", pos);
        }

        char quote = text[pos++];
        int valueStart = pos;
        int valueEnd = text.IndexOf(quote, pos);
        if (valueEnd < 0)
        {
            throw Error("Unterminated attribute value.", valueStart - 1);
        }

        if (text.IndexOf('<', valueStart, valueEnd - valueStart) >= 0)
        {
            throw Error("'<' is not allowed in an attribute value.", text.IndexOf('<', valueStart, valueEnd - valueStart));
        }

        pos = valueEnd + 1;
        return new XamlAttribute(
            text.Substring(nameSpan.Start, nameSpan.Length),
            nameSpan,
            TextSpan.FromBounds(valueStart, valueEnd),
            quote,
            Decode(valueStart, valueEnd),
            leadingWhitespace);
    }

    private XamlMarkup ParseMarkup(string open, string close, XamlMarkupKind kind)
    {
        int start = pos;
        int end = text.IndexOf(close, pos + open.Length, StringComparison.Ordinal);
        if (end < 0)
        {
            throw Error($"'{open}' is not closed with '{close}'.", start);
        }

        pos = end + close.Length;
        return new XamlMarkup(TextSpan.FromBounds(start, pos), kind);
    }

    private TextSpan ParseName()
    {
        int start = pos;
        while (pos < text.Length && IsNameChar(text[pos], pos == start))
        {
            pos++;
        }

        if (pos == start)
        {
            throw Error("Expected a name.", pos);
        }

        return TextSpan.FromBounds(start, pos);
    }

    private static bool IsNameChar(char c, bool first) =>
        char.IsLetter(c) || c == '_' || c == ':' || (!first && (char.IsDigit(c) || c is '.' or '-' || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark));

    // Decodes entity and character references; the raw text stays in the document.
    private string Decode(int start, int end)
    {
        int amp = text.IndexOf('&', start, end - start);
        if (amp < 0)
        {
            return text[start..end];
        }

        var builder = new StringBuilder(end - start);
        int i = start;
        while (i < end)
        {
            char c = text[i];
            if (c != '&')
            {
                builder.Append(c);
                i++;
                continue;
            }

            int semicolon = text.IndexOf(';', i, end - i);
            if (semicolon < 0)
            {
                throw Error("Unterminated entity reference.", i);
            }

            string entity = text[(i + 1)..semicolon];
            builder.Append(entity switch
            {
                "lt" => "<",
                "gt" => ">",
                "amp" => "&",
                "quot" => "\"",
                "apos" => "'",
                _ when entity.StartsWith("#x", StringComparison.Ordinal) && int.TryParse(entity[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int hex) => char.ConvertFromUtf32(hex),
                _ when entity.StartsWith('#') && int.TryParse(entity[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int dec) => char.ConvertFromUtf32(dec),
                _ => throw Error($"Unknown entity '&{entity};'.", i),
            });
            i = semicolon + 1;
        }

        return builder.ToString();
    }

    private bool Peek(char c) => pos < text.Length && text[pos] == c;

    private bool Peek(string s) => string.CompareOrdinal(text, pos, s, 0, s.Length) == 0;

    private void Expect(char c)
    {
        if (!Peek(c))
        {
            throw Error($"Expected '{c}'.", pos);
        }

        pos++;
    }

    private void SkipWhitespace()
    {
        while (pos < text.Length && text[pos] is ' ' or '\t' or '\r' or '\n')
        {
            pos++;
        }
    }

    private XamlSyntaxException Error(string message, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        int line = 1;
        int lineStart = 0;
        for (int i = 0; i < offset; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return new XamlSyntaxException(message, offset, line, offset - lineStart + 1);
    }
}
