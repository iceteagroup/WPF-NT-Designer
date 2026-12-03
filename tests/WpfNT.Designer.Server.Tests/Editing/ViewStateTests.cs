// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using System.Xml.Linq;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16c: the designer's view state (the shown tab, an open Expander) survives edits, reloads and a surface host
/// restart, is dropped with its element, and never reaches the source.
/// </summary>
public sealed class ViewStateTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="700" Height="400" Background="White">
            <Border x:Name="head" Canvas.Left="350" Canvas.Top="60" Width="80" Height="20" Background="Gray"/>
            <TabControl x:Name="tabs" Canvas.Left="20" Canvas.Top="20" Width="300" Height="160">
                <TabItem x:Name="first" Header="First">
                    <TextBlock x:Name="one" Text="One"/>
                </TabItem>
                <TabItem x:Name="second" Header="Second">
                    <TextBlock x:Name="two" Text="Two"/>
                </TabItem>
            </TabControl>
            <TabControl x:Name="others" Canvas.Left="350" Canvas.Top="200" Width="300" Height="160">
                <TabItem x:Name="alpha" Header="Alpha">
                    <TextBlock x:Name="a" Text="A"/>
                </TabItem>
                <TabItem x:Name="beta" Header="Beta">
                    <TextBlock x:Name="b" Text="B"/>
                </TabItem>
            </TabControl>
            <Expander x:Name="more" Canvas.Left="20" Canvas.Top="200" Width="200" Header="More">
                <TextBlock x:Name="inside" Text="Inside"/>
            </Expander>
            <Button x:Name="ok" Canvas.Left="350" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-viewstate-").FullName;
    private string file = null!;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
        designer = await Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();

        // Selection behaviors run with the glyph layer, which needs a viewport.
        await designer.Request("viewport/set", $$$"""{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":700,"height":400}""");
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task TheShownTabSurvivesAPropertyEdit()
    {
        await ShowSecondTab();
        await Select("ok");
        await SetContent("ok", "Go"); // an attribute edit: the live tree is updated in place
        await AssertShown("two", "one");
        await SetContent("tabs", null, "Width", "320"); // an edit of the TabControl itself
        await AssertShown("two", "one");
        await AddButton(); // and a full reload after it
        await AssertShown("two", "one");
        await AssertSourceUnchangedBut("Content=\"Go\"");
    }

    [Fact]
    public async Task TheShownTabSurvivesAFullReload()
    {
        await ShowSecondTab();
        await Select("ok");

        // Adding an element changes the document's structure: the whole document is loaded again.
        await AddButton();
        await AssertShown("two", "one");

        // The restored tab's content is a live element of the new load: it can be selected and edited.
        await Select("two");
        await SetContent("two", null, "Text", "Deux");
        await AssertShown("two", "one");
        Assert.Contains("Text=\"Deux\"", (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString(), StringComparison.Ordinal);

        // Deleting the element before the TabControl moves its path; the shown tab follows the control.
        await Select("ok");
        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{await Id("head")}}}"]}""");
        await AssertShown("two", "one");
    }

    // Phase 16h: an element added and removed before the TabControl in place (the live tree kept, the indexes after it
    // shifted): the shown tab stays with its control.
    [Fact]
    public async Task TheShownTabSurvivesElementsAddedAndRemovedBeforeItInPlace()
    {
        await ShowSecondTab();
        Assert.True(server.Server.Documents.TryGet(documentId, out WpfNT.Designer.Server.Documents.SurfaceDocument document));
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        string added = text.Replace("    <Border x:Name=\"head\"", "    <Border Canvas.Left=\"0\" Canvas.Top=\"0\" Width=\"5\" Height=\"5\"/>\n    <Border x:Name=\"head\"", StringComparison.Ordinal);
        Assert.NotEqual(text, added);
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(added)}}}}""");
        Assert.True(document.Host.ReloadedInPlace);
        await AssertShown("two", "one");

        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        Assert.True(document.Host.ReloadedInPlace);
        await AssertShown("two", "one");
        Assert.Equal(text, (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString());
    }

    [Fact]
    public async Task TheOpenExpanderSurvivesReloads()
    {
        await AssertShown("one", "inside");
        await Invoke("more", "Expanded in designer");
        await Select("inside");
        await Select("ok");
        await SetContent("ok", "Go");
        await AssertShown("inside");
        await AddButton();
        await AssertShown("inside");
        await AssertSourceUnchangedBut("Content=\"Go\"");
    }

    [Fact]
    public async Task ExpandedInDesignerTogglesTheExpanderAndSurvivesAReload()
    {
        Assert.StartsWith("Off:", await ToggleDescription(), StringComparison.Ordinal);
        await Invoke("more", "Expanded in designer");
        await AssertShown("inside");
        Assert.StartsWith("On:", await ToggleDescription(), StringComparison.Ordinal);
        await SetContent("ok", "Go");
        await AddButton(); // a full reload
        await AssertShown("inside");
        Assert.StartsWith("On:", await ToggleDescription(), StringComparison.Ordinal);

        // Toggled again: closed, and still closed after the next reloads (a fresh load has no content of a closed
        // Expander on the surface; the live content of one closed in place keeps its last layout).
        await Invoke("more", "Expanded in designer");
        Assert.StartsWith("Off:", await ToggleDescription(), StringComparison.Ordinal);
        await SetContent("ok", "Again");
        await AddButton();
        await AssertHidden("inside");
        Assert.StartsWith("Off:", await ToggleDescription(), StringComparison.Ordinal);
        await AssertSourceUnchangedBut("Content=\"Again\"");
    }

    // Phase 16h: a drop is applied to the live tree in place; the content of an Expander closed in place stays in the
    // visual tree with its last layout, and must not be reported on the surface (as after a fresh load).
    [Fact]
    public async Task TheContentOfAnExpanderClosedInPlaceIsNotOnTheSurfaceAfterADropInPlace()
    {
        await Invoke("more", "Expanded in designer");
        await AssertShown("inside");
        await Invoke("more", "Expanded in designer");
        await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:Button","parentId":"e0","bounds":{"x":450,"y":60,"width":0,"height":0}}""");
        await AssertHidden("inside");
    }

    [Fact]
    public async Task TheStateGoesAwayWithTheTabControl()
    {
        await ShowSecondTab();
        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{await Id("tabs")}}}"]}""");

        // The other TabControl now has the deleted one's place among the children (its path): it shows its own first tab.
        await AssertShown("a", "b");

        // Undo brings the TabControl back as written: its first tab.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        await AssertShown("one", "two");
        await AssertShown("a", "b");
    }

    [Fact]
    public async Task AControlPutBackBeforeAnotherDoesNotTakeItsState()
    {
        await Select("beta"); // the second TabControl shows its second tab
        await AssertShown("b", "a");
        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{await Id("tabs")}}}"]}""");
        await AssertShown("b", "a");

        // Undo puts the first TabControl back in front of it: each shows its own tab.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        await AssertShown("one", "two");
        await AssertShown("b", "a");
    }

    [Fact]
    public async Task TheStateGivesWayToTheSource()
    {
        await ShowSecondTab();
        await Select("ok");

        // Writing SelectedIndex in the source wins over the designer's tab.
        await SetContent("tabs", null, "SelectedIndex", "0");
        await AssertShown("one", "two");
        await SetContent("ok", "Go");
        await AssertShown("one", "two");
    }

    [Fact]
    public async Task TheStateComesBackAfterAHostRestart()
    {
        await ShowSecondTab();
        await Invoke("more", "Expanded in designer");
        await Select("ok");
        await SetContent("ok", "Go");
        int oldHost = server.Server.Hosts.HostProcessId!.Value;

        // A rebuild of the project restarts the surface host; the document is opened again in the new one, and the new
        // host's own layout shows the states (no edit after the restart).
        await server.Server.Hosts.ReloadAsync();
        Assert.NotEqual(oldHost, server.Server.Hosts.HostProcessId!.Value);
        await AssertHostShows(["two", "inside"], ["one"]);
    }

    [Fact]
    public async Task TheShownTabSurvivesReloadDesigner()
    {
        await ShowSecondTab();
        await Invoke("more", "Expanded in designer");
        int oldHost = server.Server.Hosts.HostProcessId!.Value;

        // Visual Studio's "Reload designer" (document/reload, Phase 16p) restarts the surface host: the new host shows the
        // same tab and the open Expander, with effects rendering off as well (its own view option, Phase 16p).
        await designer.Request("artboard/setPreferences", """{"effectsEnabled":false}""");
        await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.NotEqual(oldHost, server.Server.Hosts.HostProcessId!.Value);
        Assert.False(server.Server.Hosts.EffectsEnabled);
        await AssertHostShows(["two", "inside"], ["one"]);
    }

    [Fact]
    public async Task TheStateSurvivesARestartOfADocumentWithDesignTimeValues()
    {
        // d: property overrides (Phase 16p) rewrite the loaded text; the paths of the view state are the source's.
        await OpenOther(View
            .Replace("xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"", "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" mc:Ignorable=\"d\"")
            .Replace("<Border x:Name=\"head\"", "<Border x:Name=\"head\" d:Width=\"90\" d:Visibility=\"Visible\""));
        await ShowSecondTab();
        await Invoke("more", "Expanded in designer");
        await SetContent("ok", "Go");
        await AssertShown("two", "one");
        await server.Server.Hosts.ReloadAsync();
        await AssertHostShows(["two", "inside"], ["one"]);
    }

    [Fact]
    public async Task AnEditBeforeTheNextLayoutDoesNotMoveTheStateAtARestart()
    {
        await ShowSecondTab();
        await Select("ok");
        HostDocument host = Host();

        // An edit reaches the host (the Border before the TabControl is deleted) and the host restarts before any layout
        // reports the paths of the new text.
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        string edited = System.Text.RegularExpressions.Regex.Replace(text, "\\s*<Border x:Name=\"head\"[^>]*/>", string.Empty);
        Assert.NotEqual(text, edited);
        await server.Server.Hosts.ReloadAsync(host, edited);
        await server.Server.Hosts.ReloadAsync();
        await AssertHostShows(["two", "a"], ["one", "b"], edited);
    }

    [Fact]
    public async Task AStateOnATabIsShownBeforeATemplateScopeInsideItAtARestart()
    {
        await OpenOther("""
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="500" Height="300" Background="White">
                <Canvas.Resources>
                    <ControlTemplate x:Key="Round" TargetType="{x:Type Button}">
                        <Border x:Name="chrome" Background="LightGray" BorderBrush="Black" BorderThickness="1" CornerRadius="4">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                    </ControlTemplate>
                </Canvas.Resources>
                <TabControl x:Name="tabs" Canvas.Left="20" Canvas.Top="20" Width="300" Height="160">
                    <TabItem x:Name="first" Header="First">
                        <TextBlock x:Name="one" Text="One"/>
                    </TabItem>
                    <TabItem x:Name="second" Header="Second">
                        <Button x:Name="round" Content="Round" Template="{StaticResource Round}" Width="80" Height="24"/>
                    </TabItem>
                </TabControl>
            </Canvas>
            """);
        await Select("second");
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("round")}}}"}""");
        await server.Server.Hosts.ReloadAsync();

        // The restarted host shows the second tab first, so it can enter the template of the button on it again.
        await AssertHostShows(["round", "chrome"], ["one"]);
        Assert.NotNull(Host().TemplateScope);
    }

    [Fact]
    public async Task OnlyTheStatesTheDesignerChangedAreKept()
    {
        await OpenOther("""
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="700" Height="300" Background="White">
                <TabControl x:Name="tabs" Canvas.Left="20" Canvas.Top="20" Width="300" Height="160">
                    <TabItem x:Name="first" Header="First"><TextBlock x:Name="one" Text="One"/></TabItem>
                    <TabItem x:Name="second" Header="Second"><TextBlock x:Name="two" Text="Two"/></TabItem>
                </TabControl>
                <ListBox x:Name="list" Canvas.Left="350" Canvas.Top="20" Width="100" Height="100"
                         SelectedIndex="{Binding SelectedIndex, ElementName=tabs, Mode=TwoWay}">
                    <ListBoxItem Content="x"/>
                    <ListBoxItem Content="y"/>
                </ListBox>
                <TabControl x:Name="bound" Canvas.Left="350" Canvas.Top="140" Width="300" Height="140"
                            SelectedIndex="{Binding SelectedIndex, ElementName=list}">
                    <TabItem x:Name="third" Header="Third"><TextBlock x:Name="three" Text="Three"/></TabItem>
                    <TabItem x:Name="fourth" Header="Fourth"><TextBlock x:Name="four" Text="Four"/></TabItem>
                </TabControl>
            </Canvas>
            """);

        // Showing the second tab also moves the ListBox and the other TabControl through their bindings: only the tab
        // the designer showed is kept.
        await Select("second");
        HostViewState only = Assert.Single(Host().ViewState);
        Assert.Equal(("TabControl", "SelectedIndex", "1"), (only.Element, only.Kind, only.Value));

        // Selecting the bound TabControl's other tab is shown but not kept: its source binds SelectedIndex.
        await Select("fourth");
        Assert.Single(Host().ViewState);
    }

    private HostDocument Host() =>
        server.Server.Documents.TryGet(documentId, out WpfNT.Designer.Server.Documents.SurfaceDocument document) ? document.Host : throw new InvalidOperationException("No document.");

    private async Task OpenOther(string xaml)
    {
        string other = Path.Combine(dir, "Other.xaml");
        await File.WriteAllTextAsync(other, xaml.ReplaceLineEndings("\n"));
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(other)}}}}""")).GetProperty("documentId").GetInt32();
        await designer.Request("viewport/set", $$$"""{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":700,"height":400}""");
    }

    // The new host's own layout (not the session's last one) shows and hides these named elements.
    private async Task AssertHostShows(string[] shown, string[] hidden, string? text = null)
    {
        text ??= (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        List<XElement> elements = XDocument.Parse(text).Root!.DescendantsAndSelf().ToList();
        HostElementLayout[] layout = await server.Server.Hosts.LayoutAsync(Host());
        bool Shown(string name)
        {
            int index = elements.FindIndex(e => (string?)e.Attribute(x + "Name") == name);
            Assert.True(index >= 0, $"No element is named '{name}'.");
            return layout.Any(l => l.Index == index && l.Width > 0);
        }

        Assert.All(shown, n => Assert.True(Shown(n), $"'{n}' is not on the surface."));
        Assert.All(hidden, n => Assert.False(Shown(n), $"'{n}' is on the surface."));
    }

    private async Task Invoke(string name, string action)
    {
        string id = await Id(name);
        JsonElement items = (await designer.Request("action/list", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{id}}}"}""")).GetProperty("items");
        string actionId = items.EnumerateArray().Single(i => i.GetProperty("displayName").GetString() == action).GetProperty("id").GetString()!;
        await designer.Request("action/invoke", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{id}}}","actionId":"{{{actionId}}}"}""");
    }

    private async Task<string> ToggleDescription()
    {
        JsonElement items = (await designer.Request("action/list", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("more")}}}"}""")).GetProperty("items");
        return items.EnumerateArray().Single(i => i.GetProperty("displayName").GetString() == "Expanded in designer").GetProperty("description").GetString()!;
    }

    // A drop (applied in place since Phase 16h), then a comment written into the text, which the live tree cannot
    // take: the whole document is loaded again, as the drop did before 16h.
    private async Task AddButton()
    {
        await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:Button","parentId":"e0","bounds":{"x":450,"y":60,"width":0,"height":0}}""");
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        string reloaded = text.Replace("</Canvas>", "<!-- reload -->\n</Canvas>", StringComparison.Ordinal);
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(reloaded)}}}}""");
    }

    private async Task ShowSecondTab()
    {
        await AssertShown("one", "two");
        await Select("second"); // the TabItem's header, as a click on it does
        await AssertShown("two", "one");
        await Select("two"); // an element in the second tab
    }

    private async Task<JsonElement[]> Outline() =>
        [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];

    // An element's id from the current text (the outline lists only the elements on the surface).
    private async Task<string> Id(string name)
    {
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        int index = XDocument.Parse(text).Root!.DescendantsAndSelf().ToList().FindIndex(e => (string?)e.Attribute(x + "Name") == name);
        Assert.True(index >= 0, $"No element is named '{name}'.");
        return $"e{index}";
    }

    private static bool IsShown(JsonElement[] outline, string name) => outline.Any(n =>
        n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name
        && n.TryGetProperty("bounds", out JsonElement b) && b.ValueKind == JsonValueKind.Object && b.GetProperty("width").GetDouble() > 0);

    private async Task AssertShown(string name, string? hidden = null)
    {
        JsonElement[] outline = await Outline();
        Assert.True(IsShown(outline, name), $"'{name}' is not on the surface: {string.Join(", ", outline.Select(n => n.ToString()))}");
        if (hidden is not null)
        {
            Assert.False(IsShown(outline, hidden), $"'{hidden}' is on the surface.");
        }
    }

    private async Task AssertHidden(string name) => Assert.False(IsShown(await Outline(), name), $"'{name}' is on the surface.");

    private async Task Select(string name)
    {
        string id = await Id(name);
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{id}}}"],"primaryId":"{{{id}}}"}""");
    }

    private async Task SetContent(string name, string? content, string property = "Content", string? text = null) =>
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{await Id(name)}}}"],"name":"{{{property}}}","text":{{{JsonSerializer.Serialize(text ?? content)}}}}""");

    // Only the edits made through the property grid reached the source; the view state never does.
    private async Task AssertSourceUnchangedBut(string edit)
    {
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        Assert.Contains(edit, text, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedIndex", text, StringComparison.Ordinal);
        Assert.DoesNotContain("IsExpanded", text, StringComparison.Ordinal);
    }
}
