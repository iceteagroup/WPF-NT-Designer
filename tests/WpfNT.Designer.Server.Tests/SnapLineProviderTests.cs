// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Windows.Controls;
using WpfNT.Designer.Core.Editing;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Metadata;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Model;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.SurfaceHost;
using DragLine = WpfNT.Designer.Protocol.Messages.SnapLine;
using SnapLine = WpfNT.Designer.Extensibility.Interaction.SnapLine;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// A control's <see cref="SnapLineProvider"/> declares snap lines of its own, as a WinForms ControlDesigner's
/// SnapLines: its lines reach the layout snapshot and the drag's snap lines, its baseline replaces the measured one,
/// and a provider that throws is reported and leaves the element with the designer's own lines.
/// </summary>
public sealed class SnapLineProviderTests : IDisposable
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="400" Height="300">
            <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
            <TextBox x:Name="name" Canvas.Left="120" Canvas.Top="20" Width="100" Height="24" Text="Name"/>
        </Canvas>
        """;

    private readonly UiThread ui = UiThread.Start("Snap line provider test UI");

    public void Dispose() => ui.Dispose();

    [Fact]
    public async Task DeclaredLinesReachTheDragAndTheirBaselineReplacesTheMeasuredOne()
    {
        (HostElementLayout button, double? measured, DragLine[] lines) = await ui.InvokeAsync(() =>
        {
            (HostDesign design, LoadResult load, XamlDocument document, System.Windows.FrameworkElement root) = Load(typeof(PaddedButtonLines));
            HostElementLayout[] layout = LayoutCapture.Capture(load, root, design);
            int ok = Index(document, "ok");
            int name = Index(document, "name");
            double? plain = LayoutCapture.Capture(load, root).Single(e => e.Index == ok).Baseline;
            return (layout.Single(e => e.Index == ok), plain, SnapLineBuilder.Build(new LayoutSnapshot(layout), [name], 0));
        });

        Assert.Equal([("left", 6.0), ("baseline", 15.0), ("right", 74.0)], button.SnapLines!.Select(l => (l.Type, l.Offset)));
        Assert.Equal(15, button.Baseline);
        Assert.NotNull(measured);
        Assert.NotEqual(15, measured);
        string id = ComponentIds.Of(button.Index);
        Assert.Equal(
            [("left", button.X + 6), ("right", button.X + 74)],
            lines.Where(l => l.ComponentId == id && l.Filter == "custom").Select(l => (l.Type, l.Offset)));
        Assert.Contains(lines, l => l.ComponentId == id && l.Type == "baseline" && l.Offset == Math.Round(button.Y + 15, 2));
    }

    [Fact]
    public async Task AThrowingProviderIsReportedAndTheMeasuredBaselineStays()
    {
        (HostElementLayout button, double? measured, int failures) = await ui.InvokeAsync(() =>
        {
            (HostDesign design, LoadResult load, XamlDocument document, System.Windows.FrameworkElement root) = Load(typeof(BrokenLines));
            var reported = new List<FeatureFailure>();
            design.Features.Failed += reported.Add;
            int ok = Index(document, "ok");
            HostElementLayout captured = LayoutCapture.Capture(load, root, design).Single(e => e.Index == ok);
            double? plain = LayoutCapture.Capture(load, root).Single(e => e.Index == ok).Baseline;
            return (captured, plain, reported.Count);
        });

        Assert.Null(button.SnapLines);
        Assert.Equal(measured, button.Baseline);
        Assert.Equal(1, failures);
    }

    private static (HostDesign Design, LoadResult Load, XamlDocument Document, System.Windows.FrameworkElement Root) Load(Type provider)
    {
        (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(View.ReplaceLineEndings("\n")));
        var renderer = new SurfaceRenderer(load.Root);
        var features = new FeatureHost();
        var builder = new AttributeTableBuilder();
        builder.AddCustomAttributes(typeof(Button), new FeatureAttribute(provider));
        features.AddTable(builder.CreateTable());
        return (new HostDesign(document!, load, renderer.Root, features), load, document!, renderer.Root);
    }

    private static int Index(XamlDocument document, string name) =>
        document.Elements.First(e => e.Attribute("x:Name")?.Value == name).Index;

    /// <summary>A button whose text sits 6 units in from either side, with a baseline of its own and one more ignored.</summary>
    public sealed class PaddedButtonLines : SnapLineProvider
    {
        public override IEnumerable<SnapLine> GetSnapLines(ModelItem item)
        {
            double width = item.View!.Bounds.Width;
            return [new SnapLine(SnapLineType.Left, 6), new SnapLine(SnapLineType.Baseline, 15), new SnapLine(SnapLineType.Right, width - 6), new SnapLine(SnapLineType.Baseline, 99)];
        }
    }

    /// <summary>A provider that throws.</summary>
    public sealed class BrokenLines : SnapLineProvider
    {
        public override IEnumerable<SnapLine> GetSnapLines(ModelItem item) => throw new InvalidOperationException("broken");
    }
}
