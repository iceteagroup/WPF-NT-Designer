// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Core.Editing;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Editing;

/// <summary>
/// The server's snapping and grid options (Phase 16b): one value per server, shared by every session. The
/// host passes the IDE's settings on the command line and changes them with <c>designer/options</c>; the designer
/// page's toolbar changes them the same way. Sessions listen to <see cref="Changed"/> and send
/// <c>designer/optionsChanged</c>.
/// </summary>
internal sealed class DesignerSettings
{
    /// <summary>The smallest grid size accepted.</summary>
    public const double MinGridSize = 2;

    /// <summary>The largest grid size accepted.</summary>
    public const double MaxGridSize = 100;

    private readonly Lock gate = new();
    private readonly Lock announcing = new();
    private DesignerOptions current;

    public DesignerSettings(DesignerOptions? initial = null)
    {
        current = (initial ?? Defaults) with { Version = 0 };
        Validate(current.GridSize);
    }

    /// <summary>Raised after the options changed, with the new options.</summary>
    public event Action<DesignerOptions>? Changed;

    /// <summary>Gets the defaults: no grid snapping and no grid shown (as in Visual Studio), snap lines on, grid 8.</summary>
    public static DesignerOptions Defaults { get; } = new()
    {
        SnapToGrid = false,
        SnapToSnapLines = true,
        ShowGrid = false,
        GridSize = SnapLineBuilder.Spacing,
        Version = 0,
    };

    public DesignerOptions Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    /// <summary>
    /// Changes the options given; returns the options now. Raises <see cref="Changed"/> when something changed, with a
    /// version one higher than before. Changes are announced one at a time, in the order of their versions.
    /// </summary>
    public DesignerOptions Update(DesignerOptionsParams changes)
    {
        if (changes.GridSize is double size)
        {
            Validate(size);
        }

        // The announcing lock serializes change and announcement, so every listener hears the versions in order.
        lock (announcing)
        {
            DesignerOptions next;
            lock (gate)
            {
                next = current with
                {
                    SnapToGrid = changes.SnapToGrid ?? current.SnapToGrid,
                    SnapToSnapLines = changes.SnapToSnapLines ?? current.SnapToSnapLines,
                    ShowGrid = changes.ShowGrid ?? current.ShowGrid,
                    GridSize = changes.GridSize ?? current.GridSize,
                };
                if (next == current)
                {
                    return current;
                }

                next = next with { Version = current.Version + 1 };
                current = next;
            }

            Changed?.Invoke(next);
            return next;
        }
    }

    /// <summary>Throws <see cref="EditException"/> for a grid size that is not a number from 2 to 100.</summary>
    public static void Validate(double size)
    {
        if (!double.IsFinite(size) || size < MinGridSize || size > MaxGridSize)
        {
            throw new EditException($"The grid size must be from {MinGridSize} to {MaxGridSize} design units; got {size}.");
        }
    }
}
