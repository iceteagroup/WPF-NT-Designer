// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>Asks which component is at a point.</summary>
[RpcMethod("selection/hitTest", RpcMessageKind.Request, Result = typeof(HitTestResult))]
public sealed record HitTestParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the point in design units.</summary>
    public required Point Position { get; init; }

    /// <summary>
    /// Gets a value indicating whether to return every element under the point in <see cref="HitTestResult.Stack"/>
    /// (Phase 16l: Alt+click and the context menu's Select submenu reach what is underneath).
    /// </summary>
    public bool? Stack { get; init; }
}

/// <summary>Result of <c>selection/hitTest</c>.</summary>
public sealed record HitTestResult
{
    /// <summary>Gets the component at the point, or null over empty space.</summary>
    public string? ComponentId { get; init; }

    /// <summary>
    /// Gets, when <see cref="HitTestParams.Stack"/> asked for it, every component under the point, topmost first (the
    /// first is <see cref="ComponentId"/>, the last the root); null otherwise (Phase 16l).
    /// </summary>
    public string[]? Stack { get; init; }
}

/// <summary>Replaces the selection.</summary>
[RpcMethod("selection/set", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record SelectionSetParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the selected components (empty clears the selection).</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the primary selection, one of <see cref="ComponentIds"/>.</summary>
    public string? PrimaryId { get; init; }
}

/// <summary>The selection changed on the server.</summary>
[RpcMethod("selection/changed", RpcMessageKind.ServerNotification)]
public sealed record SelectionChangedParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the selected components.</summary>
    public required string[] ComponentIds { get; init; }

    /// <summary>Gets the primary selection.</summary>
    public string? PrimaryId { get; init; }
}
