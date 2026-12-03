// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// Effects rendering on or off (Phase 16p, Visual Studio's artboard toggle): with effects off, every element of a
/// surface that has an effect (its own, a style's or a template's) draws without it; turned on again, each gets back
/// exactly what it had. Only the live view changes: the source, the property grid and the run-time app keep the effect.
/// Call on the UI thread, before rendering.
/// </summary>
internal static class DesignEffects
{
    private static readonly ConditionalWeakTable<UIElement, Suppressed> Off = [];
    // How many elements have their effect taken away (a reloaded tree's are dropped with it, leaving the count high: then
    // only an extra walk happens).
    private static int suppressedCount;

    /// <summary>Applies the setting to the visual tree under <paramref name="root"/>.</summary>
    /// <param name="root">The surface's root.</param>
    /// <param name="enabled">True to draw effects.</param>
    /// <returns>Whether an element changed.</returns>
    public static bool Apply(DependencyObject root, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (enabled && suppressedCount == 0)
        {
            return false;
        }

        bool changed = false;
        Walk(root, element =>
        {
            if (!enabled && element.Effect is not null)
            {
                // The local value (or none), so that turning effects on restores a style's or template's effect too.
                if (!Off.TryGetValue(element, out _))
                {
                    suppressedCount++;
                }

                Off.AddOrUpdate(element, new Suppressed(element.ReadLocalValue(UIElement.EffectProperty)));
                element.Effect = null;
                changed = true;
            }
            else if (enabled && Off.TryGetValue(element, out Suppressed? suppressed))
            {
                Off.Remove(element);
                suppressedCount--;
                if (suppressed.Local == DependencyProperty.UnsetValue)
                {
                    element.ClearValue(UIElement.EffectProperty);
                }
                else
                {
                    element.SetValue(UIElement.EffectProperty, suppressed.Local);
                }

                changed = true;
            }
        });
        return changed;
    }

    private static void Walk(DependencyObject node, Action<UIElement> visit)
    {
        if (node is UIElement element)
        {
            visit(element);
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            Walk(VisualTreeHelper.GetChild(node, i), visit);
        }
    }

    private sealed record Suppressed(object Local);
}
