// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>
/// A lossless XAML document: the exact text (and the bytes' encoding and byte order mark) plus a node tree with
/// spans into it. <see cref="Save"/> of an unchanged document returns the original bytes; edits are applied as
/// minimal text edits (<see cref="XamlEditor"/>) and the document is re-parsed.
/// </summary>
public sealed class XamlDocument
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private XamlDocument(string text, Encoding encoding, bool byteOrderMark, IReadOnlyList<InheritedElement>? inherited = null)
    {
        Text = text;
        Encoding = encoding;
        HasByteOrderMark = byteOrderMark;
        (Nodes, Root, WrittenElements) = XamlParser.Parse(text);
        Inherited = inherited ?? [];
        InheritedElement[] missing = InheritedElements.Missing(WrittenElements, Inherited);
        Elements = missing.Length == 0
            ? WrittenElements
            : [.. WrittenElements, .. missing.Select((e, i) => InheritedElements.Entry(this, e, WrittenElements.Count + i))];
    }

    /// <summary>Gets the document text (without the byte order mark).</summary>
    public string Text { get; }

    /// <summary>Gets the encoding of the file.</summary>
    public Encoding Encoding { get; }

    /// <summary>Gets a value indicating whether the file starts with a byte order mark.</summary>
    public bool HasByteOrderMark { get; }

    /// <summary>Gets the top-level nodes (declaration, comments, whitespace, the root).</summary>
    public IReadOnlyList<XamlNode> Nodes { get; }

    /// <summary>Gets the root element.</summary>
    public XamlElement Root { get; }

    /// <summary>
    /// Gets every element in document order (<see cref="XamlElement.Index"/>), followed by the inherited ones that the
    /// document does not mention (<see cref="XamlElement.IsUnwritten"/>).
    /// </summary>
    public IReadOnlyList<XamlElement> Elements { get; }

    /// <summary>Gets the elements in the text, in document order.</summary>
    public IReadOnlyList<XamlElement> WrittenElements { get; }

    /// <summary>Gets the elements the root inherits from the XAML of its base class (see <see cref="WithInherited"/>).</summary>
    public IReadOnlyList<InheritedElement> Inherited { get; }

    /// <summary>Gets the line ending the document uses most (for inserted text).</summary>
    public string LineEnding => Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    /// <summary>Parses text (as for a new or in-memory document; saved as UTF-8 without BOM).</summary>
    /// <exception cref="XamlSyntaxException">The text is not well-formed.</exception>
    public static XamlDocument Parse(string text) => new(text, StrictUtf8, byteOrderMark: false);

    /// <summary>Decodes and parses file bytes, remembering the encoding and byte order mark.</summary>
    /// <exception cref="XamlSyntaxException">The text is not well-formed.</exception>
    /// <exception cref="DecoderFallbackException">The bytes are not valid in their encoding.</exception>
    public static XamlDocument Load(byte[] bytes)
    {
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return new XamlDocument(StrictUtf8.GetString(bytes, 3, bytes.Length - 3), StrictUtf8, byteOrderMark: true);
        }

        if (bytes is [0xFF, 0xFE, ..])
        {
            var utf16 = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
            return new XamlDocument(utf16.GetString(bytes, 2, bytes.Length - 2), utf16, byteOrderMark: true);
        }

        if (bytes is [0xFE, 0xFF, ..])
        {
            var utf16 = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
            return new XamlDocument(utf16.GetString(bytes, 2, bytes.Length - 2), utf16, byteOrderMark: true);
        }

        return new XamlDocument(StrictUtf8.GetString(bytes), StrictUtf8, byteOrderMark: false);
    }

    /// <summary>Encodes the text as it was read (same encoding, same byte order mark).</summary>
    public byte[] Save()
    {
        byte[] preamble = HasByteOrderMark ? PreambleOf(Encoding) : [];
        byte[] body = Encoding.GetBytes(Text);
        return [.. preamble, .. body];
    }

    /// <summary>Returns a new document with <paramref name="edits"/> applied, keeping the encoding.</summary>
    /// <param name="edits">Non-overlapping edits against this document's text, in any order.</param>
    public XamlDocument Apply(IReadOnlyList<SourceEdit> edits)
    {
        var builder = new StringBuilder(Text.Length + edits.Sum(e => e.NewText.Length));
        int position = 0;
        foreach (SourceEdit edit in edits.OrderBy(e => e.Start))
        {
            if (edit.Start < position || edit.End > Text.Length)
            {
                throw new ArgumentException("Edits overlap or fall outside the document.", nameof(edits));
            }

            builder.Append(Text, position, edit.Start - position).Append(edit.NewText);
            position = edit.End;
        }

        builder.Append(Text, position, Text.Length - position);
        return new XamlDocument(builder.ToString(), Encoding, HasByteOrderMark, Inherited);
    }

    /// <summary>The same document, knowing the elements its root inherits; documents made from it know them too.</summary>
    /// <param name="inherited">The inherited elements, in the order of the base class.</param>
    /// <returns>The document (this one when it knows them already).</returns>
    public XamlDocument WithInherited(IReadOnlyList<InheritedElement> inherited)
    {
        ArgumentNullException.ThrowIfNull(inherited);
        return Inherited.SequenceEqual(inherited) ? this : new XamlDocument(Text, Encoding, HasByteOrderMark, inherited);
    }

    /// <summary>The inherited element that an element of the document stands for, or null.</summary>
    /// <param name="element">The element.</param>
    public InheritedElement? InheritedBy(XamlElement element) =>
        Inherited.Count > 0 && InheritedElements.NameOf(element) is { } name ? Inherited.FirstOrDefault(i => i.Name == name) : null;

    /// <summary>Gets the 1-based line and column of an offset.</summary>
    public (int Line, int Column) Position(int offset)
    {
        int line = 1;
        int lineStart = 0;
        for (int i = 0; i < offset && i < Text.Length; i++)
        {
            if (Text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return (line, offset - lineStart + 1);
    }

    private static byte[] PreambleOf(Encoding encoding) => encoding switch
    {
        UTF8Encoding => [0xEF, 0xBB, 0xBF],
        UnicodeEncoding u when u.GetBytes("a")[0] == 0 => [0xFE, 0xFF],
        UnicodeEncoding => [0xFF, 0xFE],
        _ => [],
    };
}

/// <summary>A text edit: replace <see cref="Length"/> characters at <see cref="Start"/> with <see cref="NewText"/>.</summary>
/// <param name="Start">The offset.</param>
/// <param name="Length">The number of characters replaced.</param>
/// <param name="NewText">The replacement.</param>
public readonly record struct SourceEdit(int Start, int Length, string NewText)
{
    /// <summary>Gets the offset after the replaced range.</summary>
    public int End => Start + Length;
}
