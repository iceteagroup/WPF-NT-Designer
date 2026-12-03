// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Windows;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Model;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// Phase 16r: the surface host publishes the server's state as context items of the document's EditingContext: the
/// selection (from the Adorners request that <c>selection/set</c> sends), the tool (<c>tool/set</c>) and the view (the
/// viewport of each frame and the template scope); after a reload the tool and the view carry over.
/// </summary>
public sealed class ContextItemTests : IDisposable
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="400" Height="300">
            <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
            <Button x:Name="cancel" Canvas.Left="120" Canvas.Top="20" Width="80" Height="24" Content="Cancel"/>
        </Canvas>
        """;

    private readonly UiThread ui = UiThread.Start("Context item test UI");

    public void Dispose() => ui.Dispose();

    [Fact]
    public async Task TheHostPublishesSelectionToolAndViewAndCarriesToolAndViewOverAReload()
    {
        string[] log = await ui.InvokeAsync(() =>
        {
            (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(View.ReplaceLineEndings("\n")));
            var renderer = new SurfaceRenderer(load.Root);
            var features = new FeatureHost();
            var design = new HostDesign(document!, load, renderer.Root, features);
            var seen = new List<string>();
            design.Context.Items.Subscribe<Selection>(s => seen.Add("selection " + string.Join(",", s.SelectedObjects.Select(i => i.Name))));
            design.Context.Items.Subscribe<Tool>(t => seen.Add("tool " + (t.CreationToolboxItemId ?? "pointer")));
            design.Context.Items.Subscribe<DesignView>(v => seen.Add($"view {v.Zoom} {v.VisibleArea}"));
            int ok = document!.Elements.First(e => e.Attribute("x:Name")?.Value == "ok").Index;
            int cancel = document.Elements.First(e => e.Attribute("x:Name")?.Value == "cancel").Index;
            var viewport = new RenderViewport { Zoom = 2, Dpr = 1, ScrollX = 10, ScrollY = 5, Width = 400, Height = 200 };

            // The Adorners request of selection/set: the whole selection, primary first, and the viewport.
            design.Adorners(cancel, viewport, true, out _, [cancel]);
            design.Adorners(cancel, viewport, true, out _, [cancel, ok]);
            design.SetTool("wpf:Button");
            design.ShowViewport(viewport); // the same again: no change

            var next = new HostDesign(document, load, renderer.Root, features);
            HostDesign.CarryOver(design, next, inPlace: true);
            seen.Add($"after reload: tool {next.Context.Items.GetValue<Tool>().CreationToolboxItemId}, zoom {next.Context.Items.GetValue<DesignView>().Zoom}, selection {next.Context.Items.GetValue<Selection>().SelectedObjects.Count}");
            return seen.ToArray();
        });

        Assert.Equal(
            ["selection cancel", "view 2 10,5,200,100", "selection cancel,ok", "tool wpf:Button", "after reload: tool wpf:Button, zoom 2, selection 0"],
            log);
    }

    // A subscriber that always throws is reported until it is disabled (FailureLimit), then no longer called; the
    // failures reach the next request that reports them once, and the host keeps a bounded list.
    [Fact]
    public async Task AThrowingViewSubscriberIsCalledAtMostFailureLimitTimesAndReportedOnce()
    {
        (int calls, int reported, int disabled, int taken, int takenAgain, int bounded) = await ui.InvokeAsync(() =>
        {
            (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(View.ReplaceLineEndings("\n")));
            var renderer = new SurfaceRenderer(load.Root);
            var features = new FeatureHost();
            var design = new HostDesign(document!, load, renderer.Root, features);
            int count = 0;
            design.Context.Items.Subscribe<DesignView>(_ =>
            {
                count++;
                throw new InvalidOperationException("a broken view subscriber");
            });
            for (int i = 0; i < 100; i++)
            {
                design.ShowViewport(new RenderViewport { Zoom = 1, Dpr = 1, ScrollX = i, ScrollY = 0, Width = 400, Height = 200 });
            }

            FeatureFailure[] first = design.TakeDeferredFailures();
            int again = design.TakeDeferredFailures().Length;
            for (int i = 0; i < 500; i++)
            {
                features.ReportFailure(typeof(object).Assembly.GetTypes()[i], new InvalidOperationException("other"));
            }

            return (count, first.Length, first.Count(f => f.Disabled), first.Length, again, features.Failures.Count);
        });

        Assert.Equal(FeatureHost.FailureLimit, calls);
        Assert.Equal(FeatureHost.FailureLimit, reported);
        Assert.Equal(1, disabled);
        Assert.Equal(0, takenAgain);
        Assert.Equal(FeatureHost.MaxReported, bounded);
    }
}
