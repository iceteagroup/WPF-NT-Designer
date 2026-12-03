// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>Kind of pointer event.</summary>
public enum PointerEventKind
{
    /// <summary>Button pressed.</summary>
    [JsonStringEnumMemberName("down")]
    Down,

    /// <summary>Pointer moved.</summary>
    [JsonStringEnumMemberName("move")]
    Move,

    /// <summary>Button released.</summary>
    [JsonStringEnumMemberName("up")]
    Up,

    /// <summary>Wheel scrolled.</summary>
    [JsonStringEnumMemberName("wheel")]
    Wheel,
}

/// <summary>Kind of key event.</summary>
public enum KeyEventKind
{
    /// <summary>Key pressed.</summary>
    [JsonStringEnumMemberName("down")]
    Down,

    /// <summary>Key released.</summary>
    [JsonStringEnumMemberName("up")]
    Up,
}

/// <summary>A pointer event the client does not handle locally.</summary>
[RpcMethod("input/pointer", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record PointerInputParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the event kind.</summary>
    public required PointerEventKind Kind { get; init; }

    /// <summary>Gets the position in design units.</summary>
    public required Point Position { get; init; }

    /// <summary>Gets the pressed buttons (bit 0 primary, bit 1 secondary, bit 2 middle).</summary>
    public required int Buttons { get; init; }

    /// <summary>Gets the keyboard modifiers.</summary>
    public required Modifiers Modifiers { get; init; }

    /// <summary>Gets the click count (1 single, 2 double).</summary>
    public required int ClickCount { get; init; }

    /// <summary>Gets the horizontal wheel delta, for wheel events.</summary>
    public double? DeltaX { get; init; }

    /// <summary>Gets the vertical wheel delta, for wheel events.</summary>
    public double? DeltaY { get; init; }
}

/// <summary>A key event the client does not handle locally.</summary>
[RpcMethod("input/key", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record KeyInputParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }

    /// <summary>Gets the event kind.</summary>
    public required KeyEventKind Kind { get; init; }

    /// <summary>Gets the key value (DOM <c>KeyboardEvent.key</c>).</summary>
    public required string Key { get; init; }

    /// <summary>Gets the physical key (DOM <c>KeyboardEvent.code</c>).</summary>
    public required string Code { get; init; }

    /// <summary>Gets the keyboard modifiers.</summary>
    public required Modifiers Modifiers { get; init; }
}
