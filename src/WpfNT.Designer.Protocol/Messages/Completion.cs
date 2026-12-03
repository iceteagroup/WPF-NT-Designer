// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>
/// Completion (IntelliSense) in the split view's XAML pane (Phase 16f): what can be typed at an offset of the
/// text, from the server's catalog (toolbox, types, standard values, resources in scope).
/// </summary>
[RpcMethod("xaml/complete", RpcMessageKind.Request, Result = typeof(XamlCompleteResult))]
public sealed record XamlCompleteParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the caret: a UTF-16 offset of <see cref="Text"/> (or of <c>document/text</c> when there is no text).</summary>
    public required int Offset { get; init; }

    /// <summary>
    /// Gets the text the pane shows, typing not sent yet included (half-typed XAML does not parse, so the server never
    /// has it); null to complete in the document's own text.
    /// </summary>
    public string? Text { get; init; }

    /// <summary>
    /// Gets whether the user asked (Ctrl+Space) rather than typed: then a name the caret is inside is replaced whole
    /// (<c>&lt;Bu|tton</c>); typing replaces only what is before the caret. A closing tag's name is always replaced whole.
    /// </summary>
    public bool? Explicit { get; init; }
}

/// <summary>Result of <c>xaml/complete</c>: the items, and the part of the text an accepted item replaces (from <see cref="XamlCompleteResult.ReplaceStart"/>; what is before the caret filters the list).</summary>
public sealed record XamlCompleteResult
{
    /// <summary>Gets the items, in the order to show them (empty where nothing completes).</summary>
    public required CompletionItem[] Items { get; init; }

    /// <summary>Gets where the typed part an item replaces starts (an offset of the text).</summary>
    public required int ReplaceStart { get; init; }

    /// <summary>Gets the length of the part an item replaces: the typed part, and the rest of a closing tag's name after the caret (<c>&lt;/Gr|id&gt;</c>), or of any name when <see cref="XamlCompleteParams.Explicit"/>.</summary>
    public required int ReplaceLength { get; init; }
}

/// <summary>One completion item.</summary>
public sealed record CompletionItem
{
    /// <summary>Gets what the item is.</summary>
    public required CompletionItemKind Kind { get; init; }

    /// <summary>Gets the text shown in the list (and matched against what was typed).</summary>
    public required string Label { get; init; }

    /// <summary>Gets the text written in place of the typed part.</summary>
    public required string InsertText { get; init; }

    /// <summary>Gets where the caret goes in <see cref="InsertText"/> (between the quotes of an attribute); its end when null.</summary>
    public int? CaretOffset { get; init; }

    /// <summary>Gets a detail shown beside the label (a type, a namespace), if any.</summary>
    public string? Detail { get; init; }
}

/// <summary>The kinds of completion item.</summary>
public enum CompletionItemKind
{
    /// <summary>An element name (after <c>&lt;</c>).</summary>
    [JsonStringEnumMemberName("element")]
    Element,

    /// <summary>The closing tag of the open element (after <c>&lt;/</c>).</summary>
    [JsonStringEnumMemberName("closingTag")]
    ClosingTag,

    /// <summary>A property of the element, written as an attribute.</summary>
    [JsonStringEnumMemberName("property")]
    Property,

    /// <summary>An attached property of the parent panel (<c>Grid.Row</c>).</summary>
    [JsonStringEnumMemberName("attachedProperty")]
    AttachedProperty,

    /// <summary>An event of the element.</summary>
    [JsonStringEnumMemberName("event")]
    Event,

    /// <summary>A XAML language attribute (<c>x:Name</c>).</summary>
    [JsonStringEnumMemberName("directive")]
    Directive,

    /// <summary>An enumeration or standard value of the property.</summary>
    [JsonStringEnumMemberName("value")]
    Value,

    /// <summary>A markup extension (<c>{StaticResource</c>).</summary>
    [JsonStringEnumMemberName("markupExtension")]
    MarkupExtension,

    /// <summary>A resource key in scope.</summary>
    [JsonStringEnumMemberName("resource")]
    Resource,
}
