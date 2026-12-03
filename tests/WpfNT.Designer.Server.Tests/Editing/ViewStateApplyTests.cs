// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Model;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 16c: showing view states on live controls, whose own code can refuse them.</summary>
public sealed class ViewStateApplyTests : IDisposable
{
    private const string View = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <TabControl>
                <TabItem Header="A"/>
                <TabItem Header="B"/>
            </TabControl>
            <Expander Header="More"/>
            <TabControl SelectedIndex="{Binding Shown}">
                <TabItem Header="C"/>
                <TabItem Header="D"/>
            </TabControl>
        </StackPanel>
        """;

    private readonly UiThread ui = UiThread.Start("View state test UI");

    public void Dispose() => ui.Dispose();

    // A TabControl and an Expander whose own code throws when the designer changes them.
    private sealed class ThrowingTabs : TabControl
    {
        public bool Armed { get; set; }

        protected override void OnSelectionChanged(SelectionChangedEventArgs e)
        {
            base.OnSelectionChanged(e);
            if (Armed)
            {
                throw new InvalidOperationException("user code");
            }
        }
    }

    private sealed class ThrowingExpander : Expander
    {
        protected override void OnExpanded() => throw new InvalidOperationException("user code");
    }

    private static HostViewState[] States =>
    [
        new([0], "TabControl", "SelectedIndex", "1", null),
        new([1], "Expander", "IsExpanded", "True", null),
    ];

    [Fact]
    public async Task AControlThatThrowsLosesItsStateAndTheOthersAreShown()
    {
        (bool changed, HostViewState[] kept, int shownTab) = await ui.InvokeAsync(() =>
        {
            var tabs = new ThrowingTabs();
            tabs.Items.Add(new TabItem { Header = "A" });
            tabs.Items.Add(new TabItem { Header = "B" });
            tabs.Armed = true;
            var expander = new Expander();
            var state = new ViewState();
            XamlDocument document = XamlDocument.Parse(View);
            var model = new XamlModelService(document, new EditingContext(), _ => null);
            var live = new Dictionary<int, FrameworkElement> { [1] = tabs, [4] = expander };
            bool changed = state.Apply(States, document, null, model, i => live.GetValueOrDefault(i));
            return (changed, state.Export(), expander.IsExpanded ? 1 : 0);
        });

        Assert.True(changed);
        Assert.Equal(1, shownTab);
        Assert.Equal("IsExpanded", Assert.Single(kept).Kind);
    }

    [Fact]
    public async Task AnExpanderThatThrowsLosesItsState()
    {
        HostViewState[] kept = await ui.InvokeAsync(() =>
        {
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "A" });
            tabs.Items.Add(new TabItem { Header = "B" });
            var state = new ViewState();
            XamlDocument document = XamlDocument.Parse(View);
            var model = new XamlModelService(document, new EditingContext(), _ => null);
            var live = new Dictionary<int, FrameworkElement> { [1] = tabs, [4] = new ThrowingExpander() };
            state.Apply(States, document, null, model, i => live.GetValueOrDefault(i));
            return state.Export();
        });

        Assert.Equal("SelectedIndex", Assert.Single(kept).Kind);
    }

    [Fact]
    public async Task AStateIsNotShownOverABinding()
    {
        (HostViewState[] kept, int selected) = await ui.InvokeAsync(() =>
        {
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "C" });
            tabs.Items.Add(new TabItem { Header = "D" });
            var state = new ViewState();
            XamlDocument document = XamlDocument.Parse(View);
            var model = new XamlModelService(document, new EditingContext(), _ => null);
            state.Apply([new HostViewState([2], "TabControl", "SelectedIndex", "1", "{Binding Shown}")], document, null, model, i => i == 5 ? tabs : null);
            return (state.Export(), tabs.SelectedIndex);
        });

        Assert.Empty(kept);
        Assert.NotEqual(1, selected);
    }
}
