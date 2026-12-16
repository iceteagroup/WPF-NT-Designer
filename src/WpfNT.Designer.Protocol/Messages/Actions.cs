// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>Kind of smart-tag item.</summary>
public enum ActionItemKind
{
    /// <summary>A command (method item).</summary>
    [JsonStringEnumMemberName("method")]
    Method,

    /// <summary>A property shown in the smart-tag panel.</summary>
    [JsonStringEnumMemberName("property")]
    Property,

    /// <summary>A header.</summary>
    [JsonStringEnumMemberName("header")]
    Header,

    /// <summary>Static text.</summary>
    [JsonStringEnumMemberName("text")]
    Text,
}

/// <summary>Lists the smart-tag actions of a component (DesignerActionLists / action providers).</summary>
[RpcMethod("action/list", RpcMessageKind.Request, Result = typeof(ActionListResult))]
public sealed record ActionListParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }
}

/// <summary>One smart-tag item.</summary>
public sealed record ActionItem
{
    /// <summary>Gets the item identifier.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the kind.</summary>
    public required ActionItemKind Kind { get; init; }

    /// <summary>Gets the display name.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Gets the category, if any.</summary>
    public string? Category { get; init; }

    /// <summary>Gets the description, if any.</summary>
    public string? Description { get; init; }
}

/// <summary>Result of <c>action/list</c>.</summary>
public sealed record ActionListResult
{
    /// <summary>Gets the items.</summary>
    public required ActionItem[] Items { get; init; }
}

/// <summary>Invokes a smart-tag method item.</summary>
[RpcMethod("action/invoke", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record ActionInvokeParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the component.</summary>
    public required string ComponentId { get; init; }

    /// <summary>Gets the item.</summary>
    public required string ActionId { get; init; }
}

/// <summary>Lists the toolbox.</summary>
[RpcMethod("toolbox/list", RpcMessageKind.Request, Result = typeof(ToolboxListResult))]
public sealed record ToolboxListParams
{
    /// <summary>Gets the document whose project supplies the toolbox, or null for the default toolbox.</summary>
    public int? DocumentId { get; init; }

    /// <summary>
    /// Gets the selected component, whose context decides which items are available (their
    /// <c>[ToolboxItemFilter]</c>s against those of the element items would be added to: the selected element when it
    /// takes children or text, else the nearest one around it); null for the document's root.
    /// </summary>
    public string? ComponentId { get; init; }
}

/// <summary>One toolbox item.</summary>
public sealed record ToolboxItem
{
    /// <summary>Gets the item identifier.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the display name.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Gets the category.</summary>
    public required string Category { get; init; }

    /// <summary>Gets an icon identifier, if any.</summary>
    public string? IconId { get; init; }

    /// <summary>Gets the control's own icon as a <c>data:</c> URI (project controls with <c>[ToolboxBitmap]</c> or an embedded <c>Type.Icon.png</c>), shown instead of <see cref="IconId"/>.</summary>
    public string? IconUri { get; init; }

    /// <summary>Gets a one-line description, if any.</summary>
    public string? Description { get; init; }

    /// <summary>Gets the full name of the type the item creates, if known.</summary>
    public string? TypeName { get; init; }

    /// <summary>Gets the simple name of the assembly the type comes from, if known.</summary>
    public string? AssemblyName { get; init; }

    /// <summary>Gets the version of that assembly, if known.</summary>
    public string? AssemblyVersion { get; init; }

    /// <summary>Gets where the item comes from: <c>WPF NT</c> for the built-in controls, <c>Project (file)</c> for the project's own.</summary>
    public string? Source { get; init; }

    /// <summary>
    /// Gets a value indicating whether the item is not available in the context of the selection (its
    /// <c>[ToolboxItemFilter]</c>s do not match the context's, as in Visual Studio): shown, but not added or dragged.
    /// </summary>
    public bool? Disabled { get; init; }
}

/// <summary>Result of <c>toolbox/list</c>.</summary>
public sealed record ToolboxListResult
{
    /// <summary>Gets the items.</summary>
    public required ToolboxItem[] Items { get; init; }
}

/// <summary>
/// Choose Items (Phase 16o): lists the controls the toolbox can show (WPF NT's and those of the project's referenced
/// assemblies), each with whether it is in the toolbox, after adding and removing the given items. The choice is kept
/// per project in the designer's settings; without changes it only lists.
/// </summary>
[RpcMethod("toolbox/choose", RpcMessageKind.Request, Result = typeof(ToolboxChooseResult))]
public sealed record ToolboxChooseParams
{
    /// <summary>Gets the document whose project the choice is for.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the ids of the controls to add to the toolbox, if any.</summary>
    public string[]? Add { get; init; }

    /// <summary>Gets the ids of the controls to remove from the toolbox, if any.</summary>
    public string[]? Remove { get; init; }
}

/// <summary>A control Choose Items offers.</summary>
public sealed record ToolboxChoice
{
    /// <summary>Gets the toolbox item id the control has when it is chosen.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the control's name.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Gets the control's full type name.</summary>
    public required string TypeName { get; init; }

    /// <summary>Gets the simple name of the assembly it comes from.</summary>
    public required string AssemblyName { get; init; }

    /// <summary>Gets the version of that assembly, if known.</summary>
    public string? AssemblyVersion { get; init; }

    /// <summary>Gets a value indicating whether the control is in the toolbox.</summary>
    public required bool Chosen { get; init; }
}

/// <summary>Result of <c>toolbox/choose</c>.</summary>
public sealed record ToolboxChooseResult
{
    /// <summary>Gets the controls, by assembly and then by name.</summary>
    public required ToolboxChoice[] Controls { get; init; }
}
