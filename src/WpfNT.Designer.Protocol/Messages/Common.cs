// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace WpfNT.Designer.Protocol.Messages;

// Shared value types. All coordinates are in design units (logical pixels at 100% for WinForms, DIPs for WPF);
// only frames are in device pixels.

/// <summary>A rectangle in design units.</summary>
public sealed record Rect
{
    /// <summary>Gets the left edge.</summary>
    public required double X { get; init; }

    /// <summary>Gets the top edge.</summary>
    public required double Y { get; init; }

    /// <summary>Gets the width.</summary>
    public required double Width { get; init; }

    /// <summary>Gets the height.</summary>
    public required double Height { get; init; }
}

/// <summary>A point in design units.</summary>
public sealed record Point
{
    /// <summary>Gets the X coordinate.</summary>
    public required double X { get; init; }

    /// <summary>Gets the Y coordinate.</summary>
    public required double Y { get; init; }
}

/// <summary>A size in design units.</summary>
public sealed record Size
{
    /// <summary>Gets the width.</summary>
    public required double Width { get; init; }

    /// <summary>Gets the height.</summary>
    public required double Height { get; init; }
}

/// <summary>Keyboard modifiers held during an input event.</summary>
public sealed record Modifiers
{
    /// <summary>Gets a value indicating whether Shift is down.</summary>
    public required bool Shift { get; init; }

    /// <summary>Gets a value indicating whether Control is down.</summary>
    public required bool Ctrl { get; init; }

    /// <summary>Gets a value indicating whether Alt (Option) is down.</summary>
    public required bool Alt { get; init; }

    /// <summary>Gets a value indicating whether Meta (Command, Windows key) is down.</summary>
    public required bool Meta { get; init; }
}

/// <summary>Severity of a <see cref="Diagnostic"/>.</summary>
public enum DiagnosticSeverity
{
    /// <summary>An error.</summary>
    [JsonStringEnumMemberName("error")]
    Error,

    /// <summary>A warning.</summary>
    [JsonStringEnumMemberName("warning")]
    Warning,

    /// <summary>Information.</summary>
    [JsonStringEnumMemberName("info")]
    Info,
}

/// <summary>A problem reported to the user (load errors, designer failures, unsupported source).</summary>
public sealed record Diagnostic
{
    /// <summary>Gets the severity.</summary>
    public required DiagnosticSeverity Severity { get; init; }

    /// <summary>Gets the message shown to the user. Never contains file contents.</summary>
    public required string Message { get; init; }

    /// <summary>Gets a stable code identifying the kind of problem, if any.</summary>
    public string? Code { get; init; }

    /// <summary>Gets the source file, if the problem has a location.</summary>
    public string? Path { get; init; }

    /// <summary>Gets the 1-based line, if known.</summary>
    public int? Line { get; init; }

    /// <summary>Gets the 1-based column, if known.</summary>
    public int? Column { get; init; }

    /// <summary>Gets the component the problem belongs to, if any.</summary>
    public string? ComponentId { get; init; }

    /// <summary>Gets the exception behind the problem, when code threw (a control's constructor, a converter).</summary>
    public DiagnosticException? Exception { get; init; }
}

/// <summary>An exception behind a <see cref="Diagnostic"/>: what was thrown and where. Never contains file contents.</summary>
public sealed record DiagnosticException
{
    /// <summary>Gets the exception's type name (for example System.InvalidOperationException).</summary>
    public required string Type { get; init; }

    /// <summary>Gets the exception's message.</summary>
    public required string Message { get; init; }

    /// <summary>Gets the stack frames, innermost first (at most 40).</summary>
    public required DiagnosticFrame[] Frames { get; init; }
}

/// <summary>A stack frame of a <see cref="DiagnosticException"/>.</summary>
public sealed record DiagnosticFrame
{
    /// <summary>Gets the method, as Namespace.Type.Method.</summary>
    public required string Method { get; init; }

    /// <summary>Gets whether the frame is in the user's code (not the framework's or the designer's).</summary>
    public required bool User { get; init; }

    /// <summary>Gets the source file, when debug symbols are available.</summary>
    public string? Path { get; init; }

    /// <summary>Gets the 1-based line, when debug symbols are available.</summary>
    public int? Line { get; init; }

    /// <summary>Gets the 1-based column, when debug symbols are available.</summary>
    public int? Column { get; init; }
}

/// <summary>The result of a request that returns nothing.</summary>
public sealed record EmptyResult
{
    /// <summary>Gets the shared instance.</summary>
    public static EmptyResult Instance { get; } = new();
}
