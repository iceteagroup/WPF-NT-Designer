// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Windows.Controls;
using System.Windows.Data;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Model;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests;

/// <summary>A row of <see cref="SampleOrders"/>.</summary>
public class SampleRow
{
    /// <summary>Gets or sets the product.</summary>
    public string Product { get; set; } = string.Empty;
}

/// <summary>A design-time data type with a collection of rows.</summary>
public class SampleOrders
{
    /// <summary>Gets the rows.</summary>
    public List<SampleRow> Rows { get; } = [];
}

/// <summary>
/// Phase 16q: an item template entered on an ItemsControl without items gets one sample item of its design-time data,
/// taken out when the scope ends, and before an in-place reload hands the live tree to the next design.
/// </summary>
public sealed class SampleItemTests : IDisposable
{
    private const string View = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
              xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
              xmlns:t="clr-namespace:WpfNT.Designer.Server.Tests;assembly=WpfNT.Designer.Server.Tests"
              mc:Ignorable="d" d:DataContext="{d:DesignInstance t:SampleOrders}" Width="300" Height="200">
            <ListBox x:Name="list" ItemsSource="{Binding Rows}" Width="200" Height="120">
                <ListBox.ItemTemplate>
                    <DataTemplate>
                        <TextBlock x:Name="cell" Text="{Binding Product}"/>
                    </DataTemplate>
                </ListBox.ItemTemplate>
            </ListBox>
        </Grid>
        """;

    private readonly UiThread ui = UiThread.Start("Sample item test UI");

    public void Dispose() => ui.Dispose();

    [Fact]
    public async Task TheSampleItemIsRemovedOnLeavingTheScopeAndBeforeAnInPlaceReload()
    {
        string result = await ui.InvokeAsync(() =>
        {
            (XamlDocument? document, LoadResult load) = XamlLoader.LoadFile(Encoding.UTF8.GetBytes(View.ReplaceLineEndings("\n")));
            var renderer = new SurfaceRenderer(load.Root);
            var design = new HostDesign(document!, load, renderer.Root, new FeatureHost());
            var list = (ListBox)((Grid)load.Root).Children[0];
            int index = document!.Elements.First(e => e.LocalName == "ListBox").Index;
            var log = new List<string>();
            string State() => $"{list.Items.Count} {BindingOperations.GetBindingExpression(list, ItemsControl.ItemsSourceProperty) is not null}";

            log.Add(State());
            log.Add(design.EnterTemplate(index, "ItemTemplate") ?? "entered");
            log.Add(State() + " " + list.Items[0]?.GetType().Name);
            design.LeaveTemplate();
            log.Add(State());

            // An in-place reload: a new design over the same live tree takes the scope over, the old one leaves it first.
            design.EnterTemplate(index, "ItemTemplate");
            var next = new HostDesign(document, load, renderer.Root, new FeatureHost());
            HostDesign.CarryOver(design, next, inPlace: true);
            log.Add($"{next.TemplateScope == index} {next.TemplateProperty} {State()}");
            next.LeaveTemplate();
            log.Add(State());
            return string.Join(" | ", log);
        });

        // No items (the binding finds no data at design time); one sample row while the scope lasts; then none again,
        // and the binding is still there.
        Assert.Equal("0 True | entered | 1 True SampleRow | 0 True | True ItemTemplate 1 True | 0 True", result);
    }
}
