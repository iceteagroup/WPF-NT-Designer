// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;
using WpfNT.Designer.Protocol.JsonRpc;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>
/// Lists the resources a component sees, by scope in lookup order (the Resources panel; Phase 16s): the component's
/// own and its ancestors' <c>Resources</c>, the root's, each followed by the dictionaries merged into it, then the
/// application's (App.xaml) and the dictionaries merged into that.
/// </summary>
[RpcMethod("resource/tree", RpcMessageKind.Request, Result = typeof(ResourceTreeResult))]
public sealed record ResourceTreeParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component whose scopes are listed (the root when omitted).</summary>
    public string? ComponentId { get; init; }
}

/// <summary>Result of <c>resource/tree</c>.</summary>
public sealed record ResourceTreeResult
{
    /// <summary>Gets the scopes, nearest first.</summary>
    public required ResourceScope[] Scopes { get; init; }
}

/// <summary>A place resources are defined: an element's <c>Resources</c>, the application or a resource dictionary file.</summary>
public sealed record ResourceScope
{
    /// <summary>
    /// Gets the scope's id, which <c>resource/rename</c>, <c>resource/delete</c>, <c>resource/add</c> and
    /// <c>resource/setValue</c> take: the owning component's id in this document, or the file's full path.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>Gets the kind: element, document (the root's resources), application or dictionary.</summary>
    public required string Kind { get; init; }

    /// <summary>Gets the name to show ("Button ok", "This document", "Application", the dictionary's file name).</summary>
    public required string Name { get; init; }

    /// <summary>Gets the file the scope is in.</summary>
    public required string Path { get; init; }

    /// <summary>Gets the owning component in this document (element and document scopes).</summary>
    public string? ComponentId { get; init; }

    /// <summary>Gets the resources, in source order.</summary>
    public required ResourceItem[] Resources { get; init; }
}

/// <summary>A resource of a scope.</summary>
public sealed record ResourceItem
{
    /// <summary>Gets the key (an implicit style's is its TargetType as written).</summary>
    public required string Key { get; init; }

    /// <summary>Gets the type's name, as the element is named without its prefix (SolidColorBrush, Style, String).</summary>
    public required string TypeName { get; init; }

    /// <summary>Gets a value indicating whether it is an implicit style (no x:Key): it cannot be renamed, applied or deleted by key.</summary>
    public bool? IsImplicit { get; init; }

    /// <summary>Gets what <see cref="Preview"/> holds: color (a colour as written), gradient (the brush's markup), text (the value) or type (nothing).</summary>
    public required string PreviewKind { get; init; }

    /// <summary>Gets the preview value; omitted for <c>type</c>.</summary>
    public string? Preview { get; init; }

    /// <summary>Gets the definition's element in this document; omitted for resources of other files.</summary>
    public string? ComponentId { get; init; }

    /// <summary>Gets where the resource is defined (its element).</summary>
    public required PropertyLocateResult Definition { get; init; }
}

/// <summary>
/// Renames a resource's key (Phase 16s): its <c>x:Key</c> and every <c>{StaticResource}</c> and <c>{DynamicResource}</c>
/// reference that resolves to it, in this document (one undo step) and in the other files of its scope (App.xaml and
/// the merged dictionaries).
/// </summary>
[RpcMethod("resource/rename", RpcMessageKind.Request, Result = typeof(ResourceRenameResult))]
public sealed record ResourceRenameParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the scope the resource is defined in (a <see cref="ResourceScope.Id"/>).</summary>
    public required string Scope { get; init; }

    /// <summary>Gets the current key.</summary>
    public required string OldKey { get; init; }

    /// <summary>Gets the new key.</summary>
    public required string NewKey { get; init; }
}

/// <summary>Result of <c>resource/rename</c>.</summary>
public sealed record ResourceRenameResult
{
    /// <summary>Gets the number of references rewritten.</summary>
    public required int References { get; init; }

    /// <summary>Gets the other files written (full paths).</summary>
    public required string[] Files { get; init; }
}

/// <summary>
/// Deletes a resource's definition (Phase 16s). With references left (in this document and the other files of its
/// scope) nothing is deleted unless <see cref="Force"/> is set; the references are never touched.
/// </summary>
[RpcMethod("resource/delete", RpcMessageKind.Request, Result = typeof(ResourceDeleteResult))]
public sealed record ResourceDeleteParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the scope the resource is defined in.</summary>
    public required string Scope { get; init; }

    /// <summary>Gets the key.</summary>
    public required string Key { get; init; }

    /// <summary>Gets a value indicating whether to delete although references remain (the user confirmed).</summary>
    public bool? Force { get; init; }
}

/// <summary>Result of <c>resource/delete</c>.</summary>
public sealed record ResourceDeleteResult
{
    /// <summary>Gets a value indicating whether the definition was deleted.</summary>
    public required bool Deleted { get; init; }

    /// <summary>Gets the number of references to the key that resolve to it.</summary>
    public required int References { get; init; }
}

/// <summary>
/// Applies a resource to a component the way a drop from the Resources panel does (Phase 16s), one undo step: a brush
/// sets <c>Background</c> (<c>Fill</c> for a Shape), a style whose TargetType fits sets <c>Style</c>, both as
/// <c>{StaticResource key}</c>.
/// </summary>
[RpcMethod("resource/apply", RpcMessageKind.Request, Result = typeof(ResourceApplyResult))]
public sealed record ResourceApplyParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the resource's key (in scope of the component).</summary>
    public required string Key { get; init; }
}

/// <summary>Result of <c>resource/apply</c>.</summary>
public sealed record ResourceApplyResult
{
    /// <summary>Gets the property set (Background, Fill or Style).</summary>
    public required string PropertyName { get; init; }
}

/// <summary>What the Resources panel's "+" menu adds (Phase 16s).</summary>
public enum ResourceAddKind
{
    /// <summary>A SolidColorBrush.</summary>
    [JsonStringEnumMemberName("solidColorBrush")]
    SolidColorBrush,

    /// <summary>A LinearGradientBrush, white to black.</summary>
    [JsonStringEnumMemberName("linearGradientBrush")]
    LinearGradientBrush,

    /// <summary>An empty Style for the type of <see cref="ResourceAddParams.ComponentId"/>.</summary>
    [JsonStringEnumMemberName("style")]
    Style,

    /// <summary>A <c>sys:String</c> (the <c>sys</c> namespace is declared when missing).</summary>
    [JsonStringEnumMemberName("string")]
    String,
}

/// <summary>Adds a new resource with a generated key at the end of a scope (Phase 16s; one undo step in this document).</summary>
[RpcMethod("resource/add", RpcMessageKind.Request, Result = typeof(ResourceAddResult))]
public sealed record ResourceAddParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the scope to add to.</summary>
    public required string Scope { get; init; }

    /// <summary>Gets what to add.</summary>
    public required ResourceAddKind Kind { get; init; }

    /// <summary>Gets the component whose type a style targets (the selection); required for <c>style</c>.</summary>
    public string? ComponentId { get; init; }
}

/// <summary>Result of <c>resource/add</c>.</summary>
public sealed record ResourceAddResult
{
    /// <summary>Gets the new resource's key.</summary>
    public required string Key { get; init; }
}

/// <summary>
/// Sets a brush or colour resource's value from the brush editor (Phase 16s): a colour (<see cref="Text"/>) makes it a
/// SolidColorBrush of that colour (a Color resource gets the colour as its text), gradient markup
/// (<see cref="Markup"/>) replaces it with that brush. The key stays.
/// </summary>
[RpcMethod("resource/setValue", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ResourceSetValueParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the scope the resource is defined in.</summary>
    public required string Scope { get; init; }

    /// <summary>Gets the key.</summary>
    public required string Key { get; init; }

    /// <summary>Gets a colour (#AARRGGBB or a named colour).</summary>
    public string? Text { get; init; }

    /// <summary>Gets a LinearGradientBrush or RadialGradientBrush element without a key.</summary>
    public string? Markup { get; init; }
}
