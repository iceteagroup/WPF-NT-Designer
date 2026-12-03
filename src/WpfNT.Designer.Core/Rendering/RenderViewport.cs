// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Core.Rendering;

/// <summary>
/// The visible part of a design surface: scroll offsets in design units, size in
/// CSS pixels of the client, zoom and device pixel ratio. Layout always happens at 100%; <see cref="Scale"/> is
/// only a render transform.
/// </summary>
public sealed record RenderViewport
{
    /// <summary>The smallest zoom.</summary>
    public const double MinZoom = 0.25;

    /// <summary>The largest zoom.</summary>
    public const double MaxZoom = 8;

    /// <summary>The largest viewport side in device pixels (bounds memory: 8192² × 4 bytes = 256 MB).</summary>
    public const int MaxDeviceSize = 8192;

    /// <summary>Gets the zoom factor.</summary>
    public required double Zoom { get; init; }

    /// <summary>Gets the device pixel ratio.</summary>
    public required double Dpr { get; init; }

    /// <summary>Gets the horizontal scroll offset in design units.</summary>
    public required double ScrollX { get; init; }

    /// <summary>Gets the vertical scroll offset in design units.</summary>
    public required double ScrollY { get; init; }

    /// <summary>Gets the width in CSS pixels.</summary>
    public required double Width { get; init; }

    /// <summary>Gets the height in CSS pixels.</summary>
    public required double Height { get; init; }

    /// <summary>Gets the render scale, <c>zoom * dpr</c>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double Scale => Zoom * Dpr;

    /// <summary>Gets the width in device pixels.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int DeviceWidth => (int)Math.Round(Width * Dpr);

    /// <summary>Gets the height in device pixels.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int DeviceHeight => (int)Math.Round(Height * Dpr);

    /// <summary>Gets the left edge of the viewport in device pixels of the zoomed surface.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int DeviceX => (int)Math.Round(ScrollX * Scale);

    /// <summary>Gets the top edge of the viewport in device pixels of the zoomed surface.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int DeviceY => (int)Math.Round(ScrollY * Scale);

    /// <summary>Checks the values; returns a message for people, or null when valid.</summary>
    /// <returns>The problem, or null.</returns>
    public string? Validate()
    {
        if (!(Zoom is >= MinZoom and <= MaxZoom))
        {
            return $"zoom must be between {MinZoom} and {MaxZoom}; got {Zoom}.";
        }

        if (!(Dpr is >= 0.5 and <= 4))
        {
            return $"dpr must be between 0.5 and 4; got {Dpr}.";
        }

        if (!double.IsFinite(ScrollX) || !double.IsFinite(ScrollY))
        {
            return "scrollX and scrollY must be finite.";
        }

        if (DeviceWidth < 1 || DeviceHeight < 1 || DeviceWidth > MaxDeviceSize || DeviceHeight > MaxDeviceSize)
        {
            return $"The viewport must be 1 to {MaxDeviceSize} device pixels per side; got {DeviceWidth}x{DeviceHeight}.";
        }

        return null;
    }
}
