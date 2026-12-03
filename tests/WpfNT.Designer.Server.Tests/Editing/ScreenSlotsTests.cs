// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 16d: every open editor window has its own place on the headless screen; closing one frees it.</summary>
public sealed class ScreenSlotsTests
{
    [Fact]
    public void OpenEditorsNeverShareAPlaceAndAClosedOneFreesIt()
    {
        var slots = new ScreenSlots();
        int[] open = [slots.Take(), slots.Take(), slots.Take()];
        Assert.Equal([0, 1, 2], open);

        // A rebuild: the new window takes a place before the old one gives its own back.
        slots.Release(1);
        Assert.Equal(2, slots.InUse);
        Assert.Equal(1, slots.Take());
        Assert.Equal(3, slots.Take());
        Assert.Equal(4, slots.InUse);

        // Many rebuilds of one editor keep using the same two places, never wrapping onto an open editor.
        int current = slots.Take();
        for (int i = 0; i < 1000; i++)
        {
            int rebuilt = slots.Take();
            slots.Release(current);
            current = rebuilt;
        }

        Assert.Equal(5, slots.InUse);
        Assert.InRange(current, 4, 5);
    }
}
