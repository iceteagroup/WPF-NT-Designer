// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>Reads a document's design size (<c>d:DesignWidth</c>/<c>d:DesignHeight</c> on the root; Phase 9e).</summary>
[RpcMethod("document/designSize", RpcMessageKind.Request, Result = typeof(DesignSizeResult))]
public sealed record DesignSizeParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Result of <c>document/designSize</c>.</summary>
public sealed record DesignSizeResult
{
    /// <summary>Gets the design width, or null when not set.</summary>
    public double? Width { get; init; }

    /// <summary>Gets the design height, or null when not set.</summary>
    public double? Height { get; init; }

    /// <summary>Gets a value indicating whether the root sets its own Width or Height, which the design size does not change.</summary>
    public required bool Fixed { get; init; }
}

/// <summary>
/// Sets the design size (both values) or removes it (neither): <c>d:DesignWidth</c> and <c>d:DesignHeight</c> on the
/// root, with the <c>d</c> and <c>mc</c> namespaces declared when missing. One undo step.
/// </summary>
[RpcMethod("document/setDesignSize", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record SetDesignSizeParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the width, or null to remove the design size.</summary>
    public double? Width { get; init; }

    /// <summary>Gets the height, or null to remove the design size.</summary>
    public double? Height { get; init; }
}
