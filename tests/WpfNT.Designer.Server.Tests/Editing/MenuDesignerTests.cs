// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16q: the ContextMenu designer. While a ContextMenu's owner, the menu or one of its items is selected, the menu
/// is shown open below its owner, its items laid out so they can be selected; selecting a MenuItem opens its parents.
/// </summary>
public sealed class MenuDesignerTests : IAsyncLifetime
{
    private const string View = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300" Background="White">
            <Button x:Name="owner" Content="Owner" Width="80" Height="24" Margin="10,10,0,0" HorizontalAlignment="Left" VerticalAlignment="Top">
                <Button.ContextMenu>
                    <ContextMenu x:Name="menu">
                        <MenuItem x:Name="copy" Header="Copy"/>
                        <MenuItem x:Name="paste" Header="Paste">
                            <MenuItem x:Name="special" Header="Special"/>
                        </MenuItem>
                    </ContextMenu>
                </Button.ContextMenu>
            </Button>
            <Menu x:Name="bar" VerticalAlignment="Bottom">
                <MenuItem x:Name="file" Header="File">
                    <MenuItem x:Name="open" Header="Open"/>
                </MenuItem>
            </Menu>
            <Border x:Name="other" Width="40" Height="40" Margin="300,10,0,0" HorizontalAlignment="Left" VerticalAlignment="Top" Background="Gray"/>
        </Grid>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-menus-").FullName;
    private readonly Dictionary<string, string> ids = [];
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string file = Path.Combine(dir, "Menus.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
        designer = await Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
        // The menus follow the selection where the glyph layer is drawn, so the surface has a viewport.
        await designer.Request("viewport/set", $$$"""{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":400,"height":300}""");
        var parsed = WpfNT.Designer.Serialization.Xaml.XamlDocument.Parse(View.ReplaceLineEndings("\n"));
        foreach (var e in parsed.Elements.Where(e => e.Attribute("x:Name") is not null))
        {
            ids[e.Attribute("x:Name")!.Value] = "e" + e.Index;
        }
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    private async Task<Dictionary<string, JsonElement>> Shown()
    {
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        return nodes.Where(n => n.TryGetProperty("name", out _)).ToDictionary(n => n.GetProperty("name").GetString()!);
    }

    private async Task Select(string name) =>
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{ids[name]}}}"]}""");

    private static (double X, double Y, double W, double H) Box(JsonElement node)
    {
        JsonElement b = node.GetProperty("bounds");
        return (b.GetProperty("x").GetDouble(), b.GetProperty("y").GetDouble(), b.GetProperty("width").GetDouble(), b.GetProperty("height").GetDouble());
    }

    private async Task<string?> HitTest(double x, double y)
    {
        JsonElement hit = await designer.Request("selection/hitTest", $$$"""{"documentId":{{{documentId}}},"position":{"x":{{{x}}},"y":{{{y}}}}}""");
        return hit.TryGetProperty("componentId", out JsonElement id) ? id.GetString() : null;
    }

    [Fact]
    public async Task TheContextMenusItemsAreLaidOutWhenShown()
    {
        Assert.False((await Shown()).ContainsKey("copy"));

        // Its owner selected: the menu below the owner, its items one under the other inside it.
        await Select("owner");
        Dictionary<string, JsonElement> shown = await Shown();
        (double mx, double my, double mw, double mh) = Box(shown["menu"]);
        Assert.Equal((10d, 34d), (mx, my));
        Assert.True(mw > 40 && mh > 30, $"{mw} x {mh}");
        Assert.Equal(ids["owner"], shown["menu"].GetProperty("parentId").GetString());
        (double cx, double cy, double cw, double ch) = Box(shown["copy"]);
        (double px, double py, _, _) = Box(shown["paste"]);
        Assert.True(cw > 20 && ch > 10, $"{cw} x {ch}");
        Assert.True(cx >= mx && cy >= my && cx + cw <= mx + mw && cy + ch <= my + mh);
        Assert.Equal(cx, px);
        Assert.True(py >= cy + ch);
        Assert.Equal(ids["menu"], shown["copy"].GetProperty("parentId").GetString());
        Assert.False(shown.ContainsKey("special"));

        // Its items are selected on the surface: the hit test finds them above the document, and the menu stays.
        Assert.Equal(ids["copy"], await HitTest(cx + (cw / 2), cy + (ch / 2)));
        await Select("copy");
        Assert.True((await Shown()).ContainsKey("copy"));

        // An edit of an item keeps it shown (a reload).
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{ids["copy"]}}}"],"name":"Header","text":"Copy all"}""");
        Assert.True((await Shown()).ContainsKey("copy"));

        // Something else selected: the menu closes.
        await Select("other");
        Assert.False((await Shown()).ContainsKey("copy"));
    }

    [Fact]
    public async Task ASubmenuOpensWithItsItemSelected()
    {
        // A ContextMenu's submenu: its item selected (in the menu its owner shows) opens it, to the right of the item;
        // the submenu's own item selected keeps it open.
        await Select("owner");
        Assert.False((await Shown()).ContainsKey("special"));
        await Select("paste");
        Assert.True((await Shown()).ContainsKey("special"));
        await Select("special");
        Dictionary<string, JsonElement> shown = await Shown();
        (double px, double py, double pw, _) = Box(shown["paste"]);
        (double sx, double sy, double sw, double sh) = Box(shown["special"]);
        Assert.True(sx >= px + pw - 1, $"{sx} after {px + pw}");
        Assert.True(sy >= py && sw > 20 && sh > 10, $"{sy} / {py}");
        Assert.Equal(ids["paste"], shown["special"].GetProperty("parentId").GetString());
        Assert.Equal(ids["special"], await HitTest(sx + (sw / 2), sy + (sh / 2)));

        // An edit with the submenu's item still the primary selection (Phase 16e refreshes without running the selection
        // behaviors then): the menu and its submenu stay open after the reload, as the menus follow every refresh.
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{ids["special"]}}}"],"name":"Header","text":"Very special"}""");
        Dictionary<string, JsonElement> edited = await Shown();
        Assert.True(edited.ContainsKey("special") && edited.ContainsKey("copy"), string.Join(",", edited.Keys));

        // "Reload designer" restarts the surface host (no menu carried over) and refreshes the layout with the selection
        // unchanged (selectionChanged false, Phase 16e): the menus are opened again for the selection all the same. (Here the
        // menu's owner is selected; a selected item of the menu is kept too: ReloadDesignerKeepsASelectedSubmenuItem.)
        await Select("owner");
        while (designer.Received("glyphs/update"))
        {
            await designer.WaitFor("glyphs/update", _ => true);
        }

        int oldHost = server.Server.Hosts.HostProcessId!.Value;
        await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.NotEqual(oldHost, server.Server.Hosts.HostProcessId!.Value);
        // The layout refresh after the restart sends the selection and the glyphs again, then refreshes the menus.
        await designer.WaitFor("glyphs/update", _ => true);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        Dictionary<string, JsonElement> reloaded;
        while (!(reloaded = await Shown()).ContainsKey("copy") && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        Assert.True(reloaded.ContainsKey("menu") && reloaded.ContainsKey("copy"), string.Join(",", reloaded.Keys));

        // A Menu's submenu: below its top-level item, opened by selecting the item, then its own item.
        await Select("file");
        await Select("open");
        shown = await Shown();
        Assert.False(shown.ContainsKey("special"));
        (double fx, double fy, _, double fh) = Box(shown["file"]);
        (double ox, double oy, double ow, double oh) = Box(shown["open"]);
        Assert.True(ox >= fx && oy >= fy + fh - 1 && ow > 20 && oh > 10, $"{ox},{oy} under {fx},{fy + fh}");
        Assert.Equal(ids["file"], shown["open"].GetProperty("parentId").GetString());
        Assert.Equal(ids["open"], await HitTest(ox + (ow / 2), oy + (oh / 2)));
    }

    // Phase 16h with Phase 16q: a MenuItem added to and removed from an open submenu in place (the live tree kept): the
    // menus stay open and show the new item, as after a full reload.
    [Fact]
    public async Task AnItemAddedToAnOpenSubmenuInPlaceIsShown()
    {
        Assert.True(server.Server.Documents.TryGet(documentId, out WpfNT.Designer.Server.Documents.SurfaceDocument document));
        await Select("file");
        await Select("open");
        Assert.True((await Shown()).ContainsKey("open"));

        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        const string Open = "<MenuItem x:Name=\"open\" Header=\"Open\"/>";
        string added = text.Replace(Open, Open + "\n            <MenuItem Header=\"Save\"/>", StringComparison.Ordinal);
        Assert.NotEqual(text, added);
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(added)}}}}""");
        Assert.True(document.Host.ReloadedInPlace);

        var parsed = WpfNT.Designer.Serialization.Xaml.XamlDocument.Parse(added);
        string save = "e" + parsed.Elements.Single(e => e.Attribute("Header")?.Value == "Save").Index;
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        JsonElement saved = nodes.Single(n => n.GetProperty("componentId").GetString() == save);
        (double sx, double sy, double sw, double sh) = Box(saved);
        (double ox, double oy, _, double oh) = Box((await Shown())["open"]);
        Assert.True(sw > 20 && sh > 10 && sx == ox && sy >= oy + oh - 1, $"{sx},{sy} {sw}x{sh} under {ox},{oy + oh}");
        Assert.Equal(save, await HitTest(sx + (sw / 2), sy + (sh / 2)));

        // Taken out again, in place: the submenu stays open with its first item.
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(text)}}}}""");
        Assert.True(document.Host.ReloadedInPlace);
        Assert.True((await Shown()).ContainsKey("open"));
    }

    // The selection's component ids as the server holds them.
    private string[] Selection()
    {
        Assert.True(server.Server.Documents.TryGet(documentId, out WpfNT.Designer.Server.Documents.SurfaceDocument document));
        return [.. document.Editor!.Selection.Select(i => "e" + i)];
    }

    private async Task SetHeader(string name, string header) =>
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{ids[name]}}}"],"name":"Header","text":"{{{header}}}"}""");

    // an undo or redo keeps the selected elements that are still there, so the menus they show stay open (an undo
    // used to clear the selection, which closed them).
    [Fact]
    public async Task UndoAndRedoKeepASelectedMenuItemAndItsMenusOpen()
    {
        // A submenu's item selected: its ContextMenu and the submenu are open.
        await Select("owner");
        await Select("paste");
        await Select("special");
        Assert.True((await Shown()).ContainsKey("special"));

        await SetHeader("special", "Very special");
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.DoesNotContain("Very special", await Text(), StringComparison.Ordinal);
        Assert.Equal([ids["special"]], Selection());
        Dictionary<string, JsonElement> shown = await Shown();
        Assert.True(shown.ContainsKey("special") && shown.ContainsKey("copy"), string.Join(",", shown.Keys));

        await designer.Request("redo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("Very special", await Text(), StringComparison.Ordinal);
        Assert.Equal([ids["special"]], Selection());
        shown = await Shown();
        Assert.True(shown.ContainsKey("special") && shown.ContainsKey("copy"), string.Join(",", shown.Keys));

        // The owner selected and edited: after the undo it stays selected, its menu open.
        await Select("owner");
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{ids["owner"]}}}"],"name":"Content","text":"Owned"}""");
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.DoesNotContain("Owned", await Text(), StringComparison.Ordinal);
        Assert.Equal([ids["owner"]], Selection());
        shown = await Shown();
        Assert.True(shown.ContainsKey("menu") && shown["copy"].GetProperty("name").GetString() == "copy", string.Join(",", shown.Keys));
    }

    // an undo or redo that removes the selected item leaves nothing of it selected; the menus close with it.
    [Fact]
    public async Task ARedoThatRemovesTheSelectedItemDropsIt()
    {
        await Select("file");
        await Select("open");
        string text = await Text();
        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{ids["open"]}}}"]}""");
        Assert.DoesNotContain("x:Name=\"open\"", await Text(), StringComparison.Ordinal);

        // Undone, the item is back (selected again, as it was before the delete); selected by hand again,
        // then the delete redone: it is gone, and so is its selection.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(text, await Text());
        await Select("file");
        await Select("open");
        Assert.Equal([ids["open"]], Selection());
        Assert.True((await Shown()).ContainsKey("open"));
        await designer.Request("redo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.DoesNotContain("x:Name=\"open\"", await Text(), StringComparison.Ordinal);
        Assert.Empty(Selection());
        Assert.False((await Shown()).ContainsKey("open"));
    }

    // "Reload designer" restarts the surface host, whose first layout has no menus: a selected item of an open submenu
    // stays selected and its menus open again (it used to be dropped from the selection).
    [Fact]
    public async Task ReloadDesignerKeepsASelectedSubmenuItem()
    {
        await Select("owner");
        await Select("paste");
        await Select("special");
        Assert.True((await Shown()).ContainsKey("special"));
        while (designer.Received("glyphs/update"))
        {
            await designer.WaitFor("glyphs/update", _ => true);
        }

        int oldHost = server.Server.Hosts.HostProcessId!.Value;
        await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.NotEqual(oldHost, server.Server.Hosts.HostProcessId!.Value);
        // The refresh after the restart ends by sending the selection: the submenu's item, its menus shown again.
        JsonElement selection = await designer.WaitFor("selection/changed", _ => true);
        Assert.Equal(ids["special"], selection.GetProperty("primaryId").GetString());
        Assert.Equal([ids["special"]], Selection());
        Dictionary<string, JsonElement> reloaded = await Shown();
        Assert.True(reloaded.ContainsKey("special") && reloaded.ContainsKey("copy"), string.Join(",", reloaded.Keys));
    }

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
}
