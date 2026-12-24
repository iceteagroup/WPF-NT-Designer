// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>A range of the document text, in UTF-16 code units.</summary>
/// <param name="Start">The offset of the first character.</param>
/// <param name="Length">The number of characters.</param>
public readonly record struct TextSpan(int Start, int Length)
{
    /// <summary>Gets the offset after the last character.</summary>
    public int End => Start + Length;

    /// <summary>Creates a span from two offsets.</summary>
    public static TextSpan FromBounds(int start, int end) => new(start, end - start);
}

/// <summary>A node of the lossless XAML document. Every node knows its exact span in the original text.</summary>
public abstract class XamlNode
{
    private protected XamlNode(TextSpan span) => Span = span;

    /// <summary>Gets the node's text span (for an element: from <c>&lt;</c> to the end of its end tag).</summary>
    public TextSpan Span { get; }

    /// <summary>Gets the parent element, or null at the top level.</summary>
    public XamlElement? Parent { get; internal set; }
}

/// <summary>An element, with its attributes, children and the exact spans of its tags.</summary>
public sealed class XamlElement : XamlNode
{
    internal XamlElement(TextSpan span, string name, TextSpan nameSpan, TextSpan startTag, TextSpan? endTag, bool isEmpty,
        IReadOnlyList<XamlAttribute> attributes, IReadOnlyList<XamlNode> children, int index)
        : base(span)
    {
        Name = name;
        NameSpan = nameSpan;
        StartTag = startTag;
        EndTag = endTag;
        IsEmpty = isEmpty;
        Attributes = attributes;
        Children = children;
        Index = index;
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        Prefix = colon < 0 ? string.Empty : name[..colon];
        LocalName = colon < 0 ? name : name[(colon + 1)..];
    }

    /// <summary>Gets the qualified name as written (for example <c>Grid</c>, <c>local:Badge</c>, <c>Grid.RowDefinitions</c>).</summary>
    public string Name { get; }

    /// <summary>Gets the prefix (empty for the default namespace).</summary>
    public string Prefix { get; }

    /// <summary>Gets the local name.</summary>
    public string LocalName { get; }

    /// <summary>Gets the namespace URI the prefix resolves to, or null when it is undeclared.</summary>
    public string? NamespaceUri { get; internal set; }

    /// <summary>Gets the span of the name in the start tag.</summary>
    public TextSpan NameSpan { get; }

    /// <summary>Gets the span of the start tag, <c>&lt;</c> to <c>&gt;</c> (or <c>/&gt;</c>).</summary>
    public TextSpan StartTag { get; }

    /// <summary>Gets the span of the end tag, or null for an empty element.</summary>
    public TextSpan? EndTag { get; }

    /// <summary>Gets a value indicating whether the element is written as <c>&lt;X /&gt;</c>.</summary>
    public bool IsEmpty { get; }

    /// <summary>Gets the attributes in source order.</summary>
    public IReadOnlyList<XamlAttribute> Attributes { get; }

    /// <summary>Gets the child nodes in source order (elements, text, comments, CDATA).</summary>
    public IReadOnlyList<XamlNode> Children { get; }

    /// <summary>Gets the child elements.</summary>
    public IEnumerable<XamlElement> Elements => Children.OfType<XamlElement>();

    /// <summary>Gets the element's position in document order (0 is the root).</summary>
    public int Index { get; }

    /// <summary>Gets a value indicating whether this is an inherited element that the document's text does not have.</summary>
    public bool IsUnwritten { get; internal init; }

    /// <summary>Gets a value indicating whether this is a property element (<c>Owner.Property</c>).</summary>
    public bool IsPropertyElement => LocalName.Contains('.', StringComparison.Ordinal);

    /// <summary>Finds an attribute by its qualified name as written.</summary>
    public XamlAttribute? Attribute(string name) => Attributes.FirstOrDefault(a => a.Name == name);
}

/// <summary>An attribute with the exact spans of its name, value and the whitespace before it.</summary>
public sealed class XamlAttribute
{
    internal XamlAttribute(string name, TextSpan nameSpan, TextSpan valueSpan, char quote, string value, TextSpan leadingWhitespace)
    {
        Name = name;
        NameSpan = nameSpan;
        ValueSpan = valueSpan;
        Quote = quote;
        Value = value;
        LeadingWhitespace = leadingWhitespace;
    }

    /// <summary>Gets the qualified name as written.</summary>
    public string Name { get; }

    /// <summary>Gets the span of the name.</summary>
    public TextSpan NameSpan { get; }

    /// <summary>Gets the span of the raw value between the quotes.</summary>
    public TextSpan ValueSpan { get; }

    /// <summary>Gets the quote character, <c>"</c> or <c>'</c>.</summary>
    public char Quote { get; }

    /// <summary>Gets the value with entities decoded.</summary>
    public string Value { get; }

    /// <summary>Gets the whitespace between the previous token and the name.</summary>
    public TextSpan LeadingWhitespace { get; }

    /// <summary>Gets the span from the name to the closing quote.</summary>
    public TextSpan Span => TextSpan.FromBounds(NameSpan.Start, ValueSpan.End + 1);
}

/// <summary>Character data between tags (entities decoded in <see cref="Value"/>).</summary>
public sealed class XamlText : XamlNode
{
    internal XamlText(TextSpan span, string value)
        : base(span) => Value = value;

    /// <summary>Gets the decoded text.</summary>
    public string Value { get; }

    /// <summary>Gets a value indicating whether the text is only whitespace.</summary>
    public bool IsWhitespace => string.IsNullOrWhiteSpace(Value);
}

/// <summary>A comment, CDATA section, processing instruction, XML declaration or DOCTYPE, kept verbatim.</summary>
public sealed class XamlMarkup : XamlNode
{
    internal XamlMarkup(TextSpan span, XamlMarkupKind kind)
        : base(span) => Kind = kind;

    /// <summary>Gets the kind of markup.</summary>
    public XamlMarkupKind Kind { get; }
}

/// <summary>Kinds of <see cref="XamlMarkup"/>.</summary>
public enum XamlMarkupKind
{
    /// <summary><c>&lt;!-- --&gt;</c>.</summary>
    Comment,

    /// <summary><c>&lt;![CDATA[ ]]&gt;</c>.</summary>
    CData,

    /// <summary><c>&lt;? ?&gt;</c>, including the XML declaration.</summary>
    ProcessingInstruction,

    /// <summary><c>&lt;!DOCTYPE &gt;</c>.</summary>
    DocType,
}

/// <summary>A malformed document; <see cref="Line"/> and <see cref="Column"/> are 1-based.</summary>
public sealed class XamlSyntaxException(string message, int offset, int line, int column)
    : Exception($"{message} (line {line}, column {column})")
{
    /// <summary>Gets the offset of the problem.</summary>
    public int Offset { get; } = offset;

    /// <summary>Gets the 1-based line.</summary>
    public int Line { get; } = line;

    /// <summary>Gets the 1-based column.</summary>
    public int Column { get; } = column;
}
