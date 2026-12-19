// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// The modern controls that draw nothing of their extent while empty get the dotted design border until they have items
/// (or a data source); a modern control that always shows its extent gets none.
/// </summary>
public sealed class EmptyModernTests : IDisposable
{
    private readonly UiThread ui = UiThread.Start("Empty modern controls test UI");

    public void Dispose() => ui.Dispose();

    private static FrameworkElement Create(string name) => (FrameworkElement)Activator.CreateInstance(Type.GetType($"System.Windows.Controls.{name}, WpfNt.Modern", throwOnError: true)!)!;

    [Fact]
    public async Task EmptyModernControlsAreOutlinedUntilTheyHaveItems()
    {
        await ui.InvokeAsync(() =>
        {
            foreach (string name in (string[])["ActionCardList", "ActivityTimeline", "AvatarGroup", "ChartView", "ChipGroup", "KanbanBoard", "OrgChart", "SegmentedButton", "Sparkline", "Stepper"])
            {
                Assert.True(LayoutCapture.HasNoBorder(Create(name)), name);
            }

            foreach (string name in (string[])["ActionCard", "GanttView", "MapView", "RadialGauge"])
            {
                Assert.False(LayoutCapture.HasNoBorder(Create(name)), name);
            }

            FrameworkElement sparkline = Create("Sparkline");
            sparkline.GetType().GetProperty("Values")!.SetValue(sparkline, new double[] { 1, 2, 3 });
            Assert.False(LayoutCapture.HasNoBorder(sparkline));
            return 0;
        });
    }
}
