// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>A snap line the user placed from a ruler, across the whole design surface.</summary>
public sealed record UserSnapLine
{
    /// <summary>Gets the orientation.</summary>
    public required SnapLineOrientation Orientation { get; init; }

    /// <summary>Gets the position in design units, as the ruler shows it (X for a vertical, Y for a horizontal line).</summary>
    public required double Position { get; init; }
}

/// <summary>Reads the document's own snap lines (<c>d:SnapLines</c> on the root).</summary>
[RpcMethod("snapLines/list", RpcMessageKind.Request, Result = typeof(SnapLinesListResult))]
public sealed record SnapLinesListParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Result of <c>snapLines/list</c>.</summary>
public sealed record SnapLinesListResult
{
    /// <summary>Gets the lines: the vertical ones, then the horizontal ones, each by position.</summary>
    public required UserSnapLine[] Lines { get; init; }
}

/// <summary>Replaces the document's own snap lines (none removes <c>d:SnapLines</c>). One undo step.</summary>
[RpcMethod("snapLines/set", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record SnapLinesSetParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the lines; positions are rounded to whole units.</summary>
    public required UserSnapLine[] Lines { get; init; }
}

/// <summary>
/// Moves one of the document's own snap lines with the elements on it: an element whose opposite edge is on another
/// line is resized, any other is moved. One undo step.
/// </summary>
[RpcMethod("snapLines/move", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record SnapLinesMoveParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the line to move, as <c>snapLines/list</c> gives it.</summary>
    public required UserSnapLine Line { get; init; }

    /// <summary>Gets the new position in design units, rounded to a whole unit.</summary>
    public required double To { get; init; }
}
