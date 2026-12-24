// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Visual inheritance: a XAML file whose root is a class of the project with XAML of its own. The inherited elements are in
/// the outline, on the surface and in the property grid; an edit writes an element with the inherited one's name that
/// has only what was changed.
/// </summary>
public sealed class VisualInheritanceTests : IAsyncLifetime
{
    // What the markup compiler makes of
    //   <UserControl Width="300" Height="200"><Canvas>
    //     <StackPanel x:Name="panel" Canvas.Left="10" Canvas.Top="10" Width="120"><TextBlock x:Name="title" Text="Base"/><Button x:Name="ok" Content="OK" Height="24"/></StackPanel>
    //     <Button x:Name="close" Canvas.Left="150" Canvas.Top="10" Width="80" Height="24" Content="Close"/>
    //     <TextBox x:Name="secret" x:FieldModifier="private" Canvas.Left="150" Canvas.Top="60" Width="80" Text="hidden"/>
    //   </Canvas></UserControl>
    private const string BaseView = """
        using System.Windows;
        using System.Windows.Controls;
        using System.Windows.Markup;

        namespace CustomControls;

        public class BaseView : UserControl, IComponentConnector
        {
            internal StackPanel panel = null!;
            internal TextBlock title = null!;
            internal Button ok = null!;
            internal Button close = null!;
            private TextBox secret = null!;
            private bool _contentLoaded;

            public BaseView() => InitializeComponent();

            public void InitializeComponent()
            {
                if (_contentLoaded) return;
                _contentLoaded = true;
                Width = 300;
                Height = 200;
                title = new TextBlock { Text = "Base", Height = 16 };
                ok = new Button { Content = "OK", Height = 24 };
                panel = new StackPanel { Width = 120, Children = { title, ok } };
                close = new Button { Content = "Close", Width = 80, Height = 24 };
                secret = new TextBox { Text = "hidden", Width = 80, Height = 24 };
                Place(panel, 10, 10);
                Place(close, 150, 10);
                Place(secret, 150, 60);
                Content = new Canvas { Children = { panel, close, secret } };
                var names = new NameScope();
                NameScope.SetNameScope(this, names);
                foreach (FrameworkElement e in new FrameworkElement[] { close, ok, panel, secret, title })
                {
                    names.RegisterName(e == close ? "close" : e == ok ? "ok" : e == panel ? "panel" : e == secret ? "secret" : "title", e);
                }
            }

            private static void Place(UIElement e, double x, double y)
            {
                Canvas.SetLeft(e, x);
                Canvas.SetTop(e, y);
            }

            void IComponentConnector.Connect(int connectionId, object target) { }
        }
        """;

    private const string Derived = """
        <local:BaseView x:Class="CustomControls.DerivedView"
            xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
            xmlns:local="clr-namespace:CustomControls">
            <Button x:Name="close" Content="Cancel" />
        </local:BaseView>
        """;

    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source).Where(f => !Path.GetFileName(f).StartsWith('.')))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        await File.WriteAllTextAsync(Path.Combine(projectDir, "BaseView.cs"), BaseView);
        string view = Path.Combine(projectDir, "DerivedView.xaml");
        await File.WriteAllTextAsync(view, Derived.ReplaceLineEndings("\n"));
        string project = Path.Combine(projectDir, "CustomControls.csproj");
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string arg in new[] { "build", project, "-c", "Debug", "-nologo", "-v:q" })
        {
            info.ArgumentList.Add(arg);
        }

        using (var process = Process.Start(info)!)
        {
            string output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, output);
        }

        server = await TestServer.StartAsync(project);
        designer = await Peer.ConnectAsync(server);
        JsonElement opened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""");
        Assert.True(opened.GetProperty("diagnostics").GetArrayLength() == 0, opened.GetRawText());
        documentId = opened.GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        designer?.Dispose();
        if (server is not null)
        {
            await server.DisposeAsync();
        }

        try
        {
            Directory.Delete(projectDir, recursive: true);
        }
        catch (IOException)
        {
            // A build server may still hold a file; the directory is under artifacts/.
        }
    }

    private async Task<JsonElement[]> Outline() =>
        [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];

    private async Task<JsonElement> Node(string name) => (await Outline()).Single(n => n.TryGetProperty("name", out JsonElement v) && v.GetString() == name);

    private async Task<string> Id(string name) => (await Node(name)).GetProperty("componentId").GetString()!;

    private async Task<string> Text() => (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;

    private async Task<string> Content()
    {
        string text = await Text();
        int start = text.IndexOf('\n', text.IndexOf("clr-namespace", StringComparison.Ordinal)) + 1;
        return text[start..text.LastIndexOf('\n')].Replace("    ", string.Empty, StringComparison.Ordinal);
    }

    private async Task Set(string name, string property, string? value) =>
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{await Id(name)}}}"],"name":"{{{property}}}"{{{(value is null ? string.Empty : $",\"text\":\"{value}\"")}}}}""");

    private async Task Drag(string kind, string name, double dx, double dy, double dw = 0, double dh = 0)
    {
        JsonElement node = await Node(name);
        string id = node.GetProperty("componentId").GetString()!;
        JsonElement b = node.GetProperty("bounds");
        double At(string p) => b.GetProperty(p).GetDouble();
        string handle = kind == "resize" ? "\"handle\":\"bottomRight\"," : string.Empty;
        JsonElement package = await designer.Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"{{{kind}}}",{{{handle}}}"componentIds":["{{{id}}}"],"pointer":{"x":0,"y":0}}""");
        await designer.Request("drag/commit", FormattableString.Invariant($"{{\"sessionId\":\"{package.GetProperty("sessionId").GetString()}\",\"bounds\":[{{\"componentId\":\"{id}\",\"bounds\":{{\"x\":{At("x") + dx},\"y\":{At("y") + dy},\"width\":{At("width") + dw},\"height\":{At("height") + dh}}}}}]}}"));
    }

    private async Task Refused(string message, string method, string parameters)
    {
        string before = await Text();
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request(method, parameters));
        Assert.Contains(message, Peer.MessageOf(e), StringComparison.Ordinal);
        Assert.Equal(before, await Text());
    }

    [Fact]
    public async Task InheritedElementsAreListedSelectedAndEdited()
    {
        // The outline has the inherited elements where the base class has them.
        JsonElement[] nodes = await Outline();
        string Describe(JsonElement n) => $"{n.GetProperty("componentId").GetString()} {(n.TryGetProperty("parentId", out JsonElement p) ? p.GetString() : "-")} {(n.TryGetProperty("name", out JsonElement v) ? v.GetString() : "root")} "
            + $"{(n.TryGetProperty("isInherited", out JsonElement i) && i.GetBoolean() ? "inherited" : string.Empty)}{(n.TryGetProperty("isReadOnly", out JsonElement r) && r.GetBoolean() ? " private" : string.Empty)}";
        Assert.Equal(["e0 - root ", "e2 e0 panel inherited", "e3 e2 title inherited", "e4 e2 ok inherited", "e1 e0 close inherited", "e5 e0 secret inherited private"], nodes.Select(Describe));
        Assert.Equal(Derived.ReplaceLineEndings("\n"), await Text());

        // A click hits the inherited element, in the panel drawn under it.
        JsonElement hit = await designer.Request("selection/hitTest", $$$"""{"documentId":{{{documentId}}},"position":{"x":60,"y":36}}""");
        Assert.Equal("e4", hit.GetProperty("componentId").GetString());
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e4"],"primaryId":"e4"}""");
        JsonElement glyphs = await designer.WaitFor("glyphs/update", p => p.GetProperty("glyphs").EnumerateArray().Any(g => g.GetProperty("kind").GetString() == "grabHandle"));
        Assert.Contains(glyphs.GetProperty("glyphs").EnumerateArray(), g => g.GetProperty("kind").GetString() == "inherited" && g.GetProperty("componentId").GetString() == "e4");

        // The property grid shows the base class's values; the name is fixed.
        JsonElement listed = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e4"]}""");
        JsonElement Row(string name) => listed.GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);
        Assert.Equal(("OK", "inherited"), (Row("Content").GetProperty("displayValue").GetString(), Row("Content").GetProperty("valueSource").GetString()));
        Assert.True(Row("Name").GetProperty("isReadOnly").GetBoolean());

        // Only what is changed is written; without a change left, the element goes.
        await Set("ok", "Content", "Apply");
        Assert.Equal("<Button x:Name=\"close\" Content=\"Cancel\" />\n<Button x:Name=\"ok\" Content=\"Apply\" />", await Content());
        Assert.Equal("e2", await Id("ok"));
        await Set("ok", "Content", null);
        Assert.Equal(Derived.ReplaceLineEndings("\n"), await Text());
        listed = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{await Id("ok")}}}"]}""");
        Assert.Equal("OK", Row("Content").GetProperty("displayValue").GetString());

        // Undo and redo.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.EndsWith("<Button x:Name=\"ok\" Content=\"Apply\" />", await Content(), StringComparison.Ordinal);
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(Derived.ReplaceLineEndings("\n"), await Text());
    }

    [Fact]
    public async Task InheritedElementsMoveAndResizeWhereTheBaseClassHasThem()
    {
        await Drag("move", "close", 15, 5);
        Assert.Equal("<Button x:Name=\"close\" Content=\"Cancel\" Canvas.Left=\"165\" Canvas.Top=\"15\" />", await Content());
        await Drag("resize", "close", 0, 0, 20, 6);
        Assert.Equal("<Button x:Name=\"close\" Content=\"Cancel\" Canvas.Left=\"165\" Canvas.Top=\"15\" Width=\"100\" Height=\"30\" />", await Content());

        // In a flow panel a move changes the position among the children.
        await Drag("move", "ok", 0, -20);
        Assert.EndsWith("<Button x:Name=\"ok\" x:ChildIndex=\"0\" />", await Content(), StringComparison.Ordinal);
        JsonElement[] nodes = await Outline();
        Assert.True(Array.FindIndex(nodes, n => n.TryGetProperty("name", out JsonElement v) && v.GetString() == "ok") < Array.FindIndex(nodes, n => n.TryGetProperty("name", out JsonElement v) && v.GetString() == "title"));
    }

    [Fact]
    public async Task NewElementsGoIntoAnInheritedPanel()
    {
        await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:CheckBox","parentId":"{{{await Id("panel")}}}","bounds":{"x":10,"y":60,"width":0,"height":0}}""");
        string content = await Content();
        Assert.Contains("<StackPanel x:Name=\"panel\">\n<CheckBox", content, StringComparison.Ordinal);
        JsonElement added = (await Outline()).Single(n => n.GetProperty("typeName").GetString() == "CheckBox");
        Assert.Equal(await Id("panel"), added.GetProperty("parentId").GetString());
        Assert.False(added.TryGetProperty("isInherited", out _));

        // It is an element of this document: it can be deleted, and the panel's element goes with it.
        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{added.GetProperty("componentId").GetString()}}}"]}""");
        Assert.DoesNotContain("CheckBox", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhatOnlyTheBaseClassCanChangeIsRefused()
    {
        string ids(string id) => $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{id}}}"]}""";
        string close = await Id("close"), secret = await Id("secret"), ok = await Id("ok");
        await Refused("'close' is inherited from BaseView and cannot be deleted", "component/delete", ids(close));
        await Refused("'ok' is inherited from BaseView and cannot be deleted", "component/delete", ids(ok));
        await Refused("cannot be copied", "clipboard/copy", ids(ok));
        await Refused("cannot be cut", "clipboard/cut", ids(ok));
        await Refused("its name cannot be changed", "property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{ok}}}"],"name":"Name","text":"other"}""");
        await Refused("cannot be moved to another parent", "component/reparent", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{ok}}}"],"parentId":"e0","index":0}""");
        await Refused("'secret' is private in BaseView", "property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{secret}}}"],"name":"Text","text":"x"}""");
        JsonElement listed = await designer.Request("property/list", ids(secret));
        Assert.All(listed.GetProperty("properties").EnumerateArray(), p => Assert.True(p.GetProperty("isReadOnly").GetBoolean()));
    }
}
