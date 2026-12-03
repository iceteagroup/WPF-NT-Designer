// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16s: the Resources panel's requests (resource/tree, resource/apply, resource/rename, resource/delete,
/// resource/add, resource/setValue) on a document with nested resources, against a real surface host.
/// </summary>
public sealed class ResourcePanelTests : IAsyncLifetime
{
    private const string View = """
        <Grid x:Name="root" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300">
            <Grid.Resources>
                <SolidColorBrush x:Key="Accent" Color="#FF2E8B57"/>
                <Style x:Key="OkStyle" TargetType="{x:Type Button}">
                    <Setter Property="Foreground" Value="{StaticResource Accent}"/>
                </Style>
                <LinearGradientBrush x:Key="Fade" StartPoint="0,0" EndPoint="1,1">
                    <GradientStop Color="#FFFFFFFF" Offset="0"/>
                    <GradientStop Color="#FF000000" Offset="1"/>
                </LinearGradientBrush>
            </Grid.Resources>
            <Button x:Name="ok" Content="OK" Width="80" Height="24" HorizontalAlignment="Left" VerticalAlignment="Top" BorderBrush="{StaticResource Accent}"/>
            <Rectangle x:Name="box" Width="50" Height="50" Margin="0,40,0,0" HorizontalAlignment="Left" VerticalAlignment="Top"/>
            <StackPanel x:Name="panel" Margin="100,0,0,0">
                <StackPanel.Resources>
                    <SolidColorBrush x:Key="Accent" Color="Red"/>
                </StackPanel.Resources>
                <Border x:Name="inner" Background="{DynamicResource Accent}" Width="20" Height="20"/>
            </StackPanel>
        </Grid>
        """;

    private static readonly string Original = View.ReplaceLineEndings("\n");

    private readonly string dir = Directory.CreateTempSubdirectory("designer-resource-panel-").FullName;
    private string file = null!;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, Original);
        server = await TestServer.StartAsync();
        designer = await Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    private async Task<string> Id(string name)
    {
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        return nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name).GetProperty("componentId").GetString()!;
    }

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    private async Task<string> Apply(string name, string key) =>
        (await designer.Request("resource/apply", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id(name)}}}","key":"{{{key}}}"}""")).GetProperty("propertyName").GetString()!;

    private Task Undo() => designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");

    private static string Replace(string text, params (string From, string To)[] changes)
    {
        foreach ((string from, string to) in changes)
        {
            Assert.Contains(from, text, StringComparison.Ordinal);
            text = text.Replace(from, to, StringComparison.Ordinal);
        }

        return text;
    }

    [Fact]
    public async Task TheTreeListsTheScopesNearestFirst()
    {
        JsonElement tree = await designer.Request("resource/tree", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("inner")}}}"}""");
        JsonElement[] scopes = [.. tree.GetProperty("scopes").EnumerateArray()];
        Assert.Equal(["element", "document"], scopes.Select(s => s.GetProperty("kind").GetString()));
        Assert.Equal(["StackPanel panel", "This document"], scopes.Select(s => s.GetProperty("name").GetString()));
        Assert.Equal([await Id("panel"), "e0"], scopes.Select(s => s.GetProperty("id").GetString()));
        Assert.Equal(["Accent"], scopes[0].GetProperty("resources").EnumerateArray().Select(r => r.GetProperty("key").GetString()));

        JsonElement[] root = [.. scopes[1].GetProperty("resources").EnumerateArray()];
        Assert.Equal(["Accent", "OkStyle", "Fade"], root.Select(r => r.GetProperty("key").GetString()));
        Assert.Equal(["SolidColorBrush", "Style", "LinearGradientBrush"], root.Select(r => r.GetProperty("typeName").GetString()));
        Assert.Equal(["color", "type", "gradient"], root.Select(r => r.GetProperty("previewKind").GetString()));
        Assert.Equal("#FF2E8B57", root[0].GetProperty("preview").GetString());
        Assert.StartsWith("<LinearGradientBrush x:Key=\"Fade\"", root[2].GetProperty("preview").GetString(), StringComparison.Ordinal);

        // The definition's span is the resource's element.
        JsonElement definition = root[0].GetProperty("definition");
        Assert.Equal("<SolidColorBrush x:Key=\"Accent\" Color=\"#FF2E8B57\"/>", Original.Substring(definition.GetProperty("start").GetInt32(), definition.GetProperty("length").GetInt32()));
        Assert.Equal(5, definition.GetProperty("line").GetInt32());

        // From the root, only the document's own scope.
        JsonElement fromRoot = await designer.Request("resource/tree", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(["document"], fromRoot.GetProperty("scopes").EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task ABrushSetsABackgroundOnAButtonAndAFillOnARectangleEachOneUndoStep()
    {
        Assert.Equal("Background", await Apply("ok", "Accent"));
        Assert.Equal(Replace(Original, ("BorderBrush=\"{StaticResource Accent}\"/>", "BorderBrush=\"{StaticResource Accent}\" Background=\"{StaticResource Accent}\"/>")), await Text());

        Assert.Equal("Fill", await Apply("box", "Fade"));
        string both = Replace(Original,
            ("BorderBrush=\"{StaticResource Accent}\"/>", "BorderBrush=\"{StaticResource Accent}\" Background=\"{StaticResource Accent}\"/>"),
            ("VerticalAlignment=\"Top\"/>\n    <StackPanel", "VerticalAlignment=\"Top\" Fill=\"{StaticResource Fade}\"/>\n    <StackPanel"));
        Assert.Equal(both, await Text());

        // Each drop is one undo step.
        await Undo();
        Assert.Equal(Replace(Original, ("BorderBrush=\"{StaticResource Accent}\"/>", "BorderBrush=\"{StaticResource Accent}\" Background=\"{StaticResource Accent}\"/>")), await Text());
        await Undo();
        Assert.Equal(Original, await Text());
    }

    [Fact]
    public async Task AStyleSetsStyleOnlyOnItsTargetType()
    {
        Assert.Equal("Style", await Apply("ok", "OkStyle"));
        Assert.Contains("BorderBrush=\"{StaticResource Accent}\" Style=\"{StaticResource OkStyle}\"/>", await Text(), StringComparison.Ordinal);
        string text = await Text();

        // A Rectangle is not a Button; a key not in scope and a resource that is not a brush or style are refused.
        Assert.Equal(-32602, await designer.ErrorOf("resource/apply", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("box")}}}","key":"OkStyle"}"""));
        Assert.Equal(-32602, await designer.ErrorOf("resource/apply", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("ok")}}}","key":"Missing"}"""));
        Assert.Equal(text, await Text());
    }

    [Fact]
    public async Task ARenameUpdatesTheDefinitionAndEveryReferenceAsOneUndoStep()
    {
        JsonElement result = await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":"e0","oldKey":"Accent","newKey":"Brand"}""");
        Assert.Equal(2, result.GetProperty("references").GetInt32());
        Assert.Empty(result.GetProperty("files").EnumerateArray());

        // The StackPanel's own Accent hides the root's from the Border: that reference and definition stay.
        string expected = Replace(Original,
            ("<SolidColorBrush x:Key=\"Accent\" Color=\"#FF2E8B57\"/>", "<SolidColorBrush x:Key=\"Brand\" Color=\"#FF2E8B57\"/>"),
            ("Value=\"{StaticResource Accent}\"", "Value=\"{StaticResource Brand}\""),
            ("BorderBrush=\"{StaticResource Accent}\"", "BorderBrush=\"{StaticResource Brand}\""));
        Assert.Equal(expected, await Text());
        Assert.Contains("Background=\"{DynamicResource Accent}\"", expected, StringComparison.Ordinal);

        // One undo step takes all of it back.
        await Undo();
        Assert.Equal(Original, await Text());

        // A key the dictionary already has, and a key that cannot be written, are refused.
        Assert.Equal(-32602, await designer.ErrorOf("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":"e0","oldKey":"Accent","newKey":"Fade"}"""));
        Assert.Equal(-32602, await designer.ErrorOf("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":"e0","oldKey":"Accent","newKey":"a b"}"""));
        Assert.Equal(Original, await Text());
    }

    [Fact]
    public async Task ARenameRewritesNestedAndElementReferences()
    {
        string withNested = Replace(Original,
            ("Content=\"OK\"", "Content=\"{Binding Name, Converter={StaticResource Accent}}\" Tag=\"{StaticResource ResourceKey=Accent}\" ToolTip=\"{}{StaticResource Accent}\""),
            ("<Rectangle x:Name=\"box\" Width=\"50\" Height=\"50\" Margin=\"0,40,0,0\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\"/>",
             "<Rectangle x:Name=\"box\" Width=\"50\" Height=\"50\" Margin=\"0,40,0,0\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\">\n        <Rectangle.Fill>\n            <StaticResource ResourceKey=\"Accent\"/>\n        </Rectangle.Fill>\n    </Rectangle>"));
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(withNested)}}}}""");
        JsonElement result = await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":"e0","oldKey":"Accent","newKey":"Brand"}""");
        Assert.Equal(5, result.GetProperty("references").GetInt32());
        string text = await Text();
        Assert.Contains("Content=\"{Binding Name, Converter={StaticResource Brand}}\" Tag=\"{StaticResource ResourceKey=Brand}\"", text, StringComparison.Ordinal);
        Assert.Contains("<StaticResource ResourceKey=\"Brand\"/>", text, StringComparison.Ordinal);
        // An escaped literal is text, not a reference.
        Assert.Contains("ToolTip=\"{}{StaticResource Accent}\"", text, StringComparison.Ordinal);
    }

    private const string Nested = """
        <Grid x:Name="root" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300">
            <Grid.Resources>
                <SolidColorBrush x:Key="Accent" Color="Green"/>
                <SolidColorBrush x:Key="Fade" Color="Gray"/>
                <SolidColorBrush x:Key="Shade" Color="Black"/>
            </Grid.Resources>
            <Button x:Name="ok" Width="80" Height="24" HorizontalAlignment="Left" VerticalAlignment="Top" Background="{StaticResource Shade}"/>
            <StackPanel x:Name="panel" Margin="100,0,0,0">
                <StackPanel.Resources>
                    <ResourceDictionary>
                        <ResourceDictionary.MergedDictionaries>
                            <ResourceDictionary Source="Merged.xaml"/>
                        </ResourceDictionary.MergedDictionaries>
                        <SolidColorBrush x:Key="Local" Color="Red"/>
                    </ResourceDictionary>
                </StackPanel.Resources>
                <Border x:Name="inner" Background="{StaticResource Accent}" BorderBrush="{StaticResource Fade}" Tag="{StaticResource Shade}" Width="20" Height="20"/>
            </StackPanel>
        </Grid>
        """;

    private async Task<string> UseNested()
    {
        await File.WriteAllTextAsync(Path.Combine(dir, "Merged.xaml"), """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <SolidColorBrush x:Key="Shade" Color="White"/>
            </ResourceDictionary>
            """);
        string text = Nested.ReplaceLineEndings("\n");
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(text)}}}}""");
        Assert.Equal(text, await Text());
        return text;
    }

    [Fact]
    public async Task ARenameThatWouldChangeWhatAReferenceFindsIsRefused()
    {
        string text = await UseNested();
        string panel = await Id("panel");

        // The Border's Fade would find the StackPanel's own key once the root's Fade is named Local.
        Assert.Equal(-32602, await designer.ErrorOf("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":"e0","oldKey":"Fade","newKey":"Local"}"""));

        // The Border's Accent (the root's) would find the StackPanel's key once that is named Accent.
        Assert.Equal(-32602, await designer.ErrorOf("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":"{{{panel}}}","oldKey":"Local","newKey":"Accent"}"""));
        Assert.Equal(text, await Text());

        // A key nothing else uses is fine.
        await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":"e0","oldKey":"Fade","newKey":"Muted"}""");
        Assert.Equal(text.Replace("x:Key=\"Fade\"", "x:Key=\"Muted\"", StringComparison.Ordinal).Replace("{StaticResource Fade}", "{StaticResource Muted}", StringComparison.Ordinal), await Text());
    }

    [Fact]
    public async Task ADictionaryMergedIntoAnElementHidesTheRootsKey()
    {
        string text = await UseNested();

        // The Border's Shade finds Merged.xaml's (merged into the StackPanel), not the root's: one reference, the Button's.
        JsonElement refused = await designer.Request("resource/delete", $$$"""{"documentId":{{{documentId}}},"scope":"e0","key":"Shade"}""");
        Assert.Equal(1, refused.GetProperty("references").GetInt32());
        JsonElement result = await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":"e0","oldKey":"Shade","newKey":"Tone"}""");
        Assert.Equal(1, result.GetProperty("references").GetInt32());
        Assert.Empty(result.GetProperty("files").EnumerateArray());
        Assert.Equal(text.Replace("x:Key=\"Shade\"", "x:Key=\"Tone\"", StringComparison.Ordinal).Replace("Background=\"{StaticResource Shade}\"", "Background=\"{StaticResource Tone}\"", StringComparison.Ordinal), await Text());
        Assert.Contains("Tag=\"{StaticResource Shade}\"", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSurfaceFollowsARenameAndAColourChange()
    {
        // A rename changes attribute values only (the host updates its tree in place): the new key is what the surface
        // finds, the old one is gone.
        await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":"e0","oldKey":"Fade","newKey":"Shade"}""");
        Assert.Equal("Fill", await Apply("box", "Shade"));
        Assert.Equal(-32602, await designer.ErrorOf("resource/apply", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id("ok")}}}","key":"Fade"}"""));

        // After a colour change (in place too), the brush still applies. The pixels are checked in resources.spec.ts.
        await designer.Request("resource/setValue", $$$"""{"documentId":{{{documentId}}},"scope":"e0","key":"Accent","text":"#FF0000FF"}""");
        Assert.Equal("Background", await Apply("ok", "Accent"));
        Assert.Contains("<SolidColorBrush x:Key=\"Accent\" Color=\"#FF0000FF\"/>", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletingAReferencedResourceIsRefusedUnlessConfirmed()
    {
        JsonElement refused = await designer.Request("resource/delete", $$$"""{"documentId":{{{documentId}}},"scope":"e0","key":"Accent"}""");
        Assert.False(refused.GetProperty("deleted").GetBoolean());
        Assert.Equal(2, refused.GetProperty("references").GetInt32());
        Assert.Equal(Original, await Text());

        // An unreferenced one goes at once, as one undo step, its lines with it.
        JsonElement fade = await designer.Request("resource/delete", $$$"""{"documentId":{{{documentId}}},"scope":"e0","key":"Fade"}""");
        Assert.True(fade.GetProperty("deleted").GetBoolean());
        Assert.Equal(Replace(Original, ("        <LinearGradientBrush x:Key=\"Fade\" StartPoint=\"0,0\" EndPoint=\"1,1\">\n            <GradientStop Color=\"#FFFFFFFF\" Offset=\"0\"/>\n            <GradientStop Color=\"#FF000000\" Offset=\"1\"/>\n        </LinearGradientBrush>\n", string.Empty)), await Text());
        await Undo();
        Assert.Equal(Original, await Text());

        // Confirmed: the definition goes, the references stay.
        JsonElement forced = await designer.Request("resource/delete", $$$"""{"documentId":{{{documentId}}},"scope":"e0","key":"Accent","force":true}""");
        Assert.True(forced.GetProperty("deleted").GetBoolean());
        string text = await Text();
        Assert.DoesNotContain("x:Key=\"Accent\" Color=\"#FF2E8B57\"", text, StringComparison.Ordinal);
        Assert.Contains("BorderBrush=\"{StaticResource Accent}\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheBrushEditorSetsAColourOrAGradientKeepingTheKey()
    {
        await designer.Request("resource/setValue", $$$"""{"documentId":{{{documentId}}},"scope":"e0","key":"Accent","text":"#FF112233"}""");
        Assert.Equal(Replace(Original, ("x:Key=\"Accent\" Color=\"#FF2E8B57\"", "x:Key=\"Accent\" Color=\"#FF112233\"")), await Text());
        await Undo();

        string gradient = "<LinearGradientBrush StartPoint=\"0,0.5\" EndPoint=\"1,0.5\">\n    <GradientStop Color=\"#FFFF0000\" Offset=\"0\"/>\n    <GradientStop Color=\"#FF0000FF\" Offset=\"1\"/>\n</LinearGradientBrush>";
        await designer.Request("resource/setValue", $$$"""{"documentId":{{{documentId}}},"scope":"e0","key":"Accent","markup":{{{JsonSerializer.Serialize(gradient)}}}}""");
        Assert.Equal(Replace(Original, ("<SolidColorBrush x:Key=\"Accent\" Color=\"#FF2E8B57\"/>",
            "<LinearGradientBrush x:Key=\"Accent\" StartPoint=\"0,0.5\" EndPoint=\"1,0.5\">\n            <GradientStop Color=\"#FFFF0000\" Offset=\"0\"/>\n            <GradientStop Color=\"#FF0000FF\" Offset=\"1\"/>\n        </LinearGradientBrush>")), await Text());

        // A style is not a brush.
        Assert.Equal(-32600, await designer.ErrorOf("resource/setValue", $$$"""{"documentId":{{{documentId}}},"scope":"e0","key":"OkStyle","text":"Red"}"""));
    }

    [Fact]
    public async Task ThePlusMenuAddsWithAFreshKeyCreatingResourcesAndSysWhenMissing()
    {
        string ok = await Id("ok");
        Assert.Equal("ButtonStyle1", (await designer.Request("resource/add", $$$"""{"documentId":{{{documentId}}},"scope":"e0","kind":"style","componentId":"{{{ok}}}"}""")).GetProperty("key").GetString());
        Assert.Contains("    </LinearGradientBrush>\n        <Style x:Key=\"ButtonStyle1\" TargetType=\"{x:Type Button}\"/>\n    </Grid.Resources>", await Text(), StringComparison.Ordinal);
        await Undo();

        // The Rectangle has no Resources yet: they are made; the System namespace is declared on the root.
        string box = await Id("box");
        Assert.Equal("String1", (await designer.Request("resource/add", $$$"""{"documentId":{{{documentId}}},"scope":"{{{box}}}","kind":"string"}""")).GetProperty("key").GetString());
        string text = await Text();
        Assert.Contains("xmlns:sys=\"clr-namespace:System;assembly=mscorlib\"", text, StringComparison.Ordinal);
        Assert.Contains("VerticalAlignment=\"Top\">\n        <Rectangle.Resources>\n            <sys:String x:Key=\"String1\">Text</sys:String>\n        </Rectangle.Resources>\n    </Rectangle>", text, StringComparison.Ordinal);

        // Keys of every scope count: a new brush is Brush1, a second Brush2.
        Assert.Equal("Brush1", (await designer.Request("resource/add", $$$"""{"documentId":{{{documentId}}},"scope":"e0","kind":"solidColorBrush"}""")).GetProperty("key").GetString());
        Assert.Equal("Brush2", (await designer.Request("resource/add", $$$"""{"documentId":{{{documentId}}},"scope":"{{{await Id("panel")}}}","kind":"solidColorBrush"}""")).GetProperty("key").GetString());
    }

    [Fact]
    public async Task OnlyTheDocumentsScopeFilesCanBeWritten()
    {
        string other = Path.Combine(dir, "Other.xaml");
        await File.WriteAllTextAsync(other, "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><SolidColorBrush x:Key=\"Accent\" Color=\"Red\"/></ResourceDictionary>");
        Assert.Equal(-32602, await designer.ErrorOf("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(other)}}},"oldKey":"Accent","newKey":"X"}"""));
        Assert.Equal(-32602, await designer.ErrorOf("resource/delete", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(other)}}},"key":"Accent","force":true}"""));
        Assert.Contains("x:Key=\"Accent\"", await File.ReadAllTextAsync(other), StringComparison.Ordinal);
    }
}

/// <summary>
/// Phase 16s: the Resources panel's scopes beyond the document (merged dictionaries, App.xaml and its dictionaries),
/// on a copy of the CustomControls sample.
/// </summary>
public sealed class ResourcePanelProjectTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="600" Height="400">
            <Canvas.Resources>
                <ResourceDictionary>
                    <ResourceDictionary.MergedDictionaries>
                        <ResourceDictionary Source="Local.xaml"/>
                    </ResourceDictionary.MergedDictionaries>
                    <SolidColorBrush x:Key="Own" Color="Orange"/>
                </ResourceDictionary>
            </Canvas.Resources>
            <Button x:Name="ok" Canvas.Left="10" Canvas.Top="10" Width="100" Content="OK" BorderBrush="{StaticResource Accent}">
                <Button.Resources>
                    <sys:String xmlns:sys="clr-namespace:System;assembly=mscorlib" x:Key="Caption">Hello</sys:String>
                </Button.Resources>
            </Button>
        </Canvas>
        """;

    private const string Local = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <SolidColorBrush x:Key="Near" Color="Teal"/>
        </ResourceDictionary>
        """;

    private const string App = """
        <Application xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Application.Resources>
                <ResourceDictionary>
                    <ResourceDictionary.MergedDictionaries>
                        <ResourceDictionary Source="Brushes.xaml"/>
                    </ResourceDictionary.MergedDictionaries>
                    <SolidColorBrush x:Key="Accent" Color="#FF2E8B57"/>
                    <SolidColorBrush x:Key="Shared" Color="Navy"/>
                    <SolidColorBrush x:Key="Lonely" Color="Plum"/>
                </ResourceDictionary>
            </Application.Resources>
        </Application>
        """;

    private const string Brushes = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <SolidColorBrush x:Key="Muted" Color="Gray"/>
            <Style x:Key="Framed" TargetType="Border">
                <Setter Property="BorderBrush" Value="{DynamicResource Shared}"/>
            </Style>
        </ResourceDictionary>
        """;

    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string f in Directory.GetFiles(source, "*.cs").Concat(Directory.GetFiles(source, "*.csproj")).Concat(Directory.GetFiles(source, "*.xaml")).Concat(Directory.GetFiles(source, "*.png")))
        {
            File.Copy(f, Path.Combine(projectDir, Path.GetFileName(f)));
        }

        await File.WriteAllTextAsync(AppPath, App.ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(BrushesPath, Brushes.ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(LocalPath, Local.ReplaceLineEndings("\n"));
        string project = Path.Combine(projectDir, "CustomControls.csproj");
        await BuildAsync(project);
        string view = Path.Combine(projectDir, "Orders.xaml");
        await File.WriteAllTextAsync(view, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync(project);
        designer = await Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        try
        {
            Directory.Delete(projectDir, recursive: true);
        }
        catch (IOException)
        {
            // A build server may still hold a file; the directory is under artifacts/.
        }
    }

    private string AppPath => Path.Combine(projectDir, "App.xaml");

    private string BrushesPath => Path.Combine(projectDir, "Brushes.xaml");

    private string LocalPath => Path.Combine(projectDir, "Local.xaml");

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    private async Task<string> ButtonId()
    {
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        return nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == "ok").GetProperty("componentId").GetString()!;
    }

    [Fact]
    public async Task TheTreeListsEveryScopeInLookupOrderAppXamlIncluded()
    {
        string button = await ButtonId();
        JsonElement[] scopes = [.. (await designer.Request("resource/tree", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{button}}}"}""")).GetProperty("scopes").EnumerateArray()];

        // The Button's own, the root's and the dictionary merged into it, then the application and its dictionary.
        Assert.Equal(["element", "document", "dictionary", "application", "dictionary"], scopes.Select(s => s.GetProperty("kind").GetString()));
        Assert.Equal(["Button ok", "This document", "Local.xaml", "Application", "Brushes.xaml"], scopes.Select(s => s.GetProperty("name").GetString()));
        Assert.Equal([button, "e0", Path.GetFullPath(LocalPath), Path.GetFullPath(AppPath), Path.GetFullPath(BrushesPath)], scopes.Select(s => s.GetProperty("id").GetString()));
        string[][] keys = [.. scopes.Select(s => s.GetProperty("resources").EnumerateArray().Select(r => r.GetProperty("key").GetString()!).ToArray())];
        Assert.Equal([["Caption"], ["Own"], ["Near"], ["Accent", "Shared", "Lonely"], ["Muted", "Framed"]], keys);

        // Previews: the string's value, the colours as written; other files' resources have no component.
        JsonElement caption = scopes[0].GetProperty("resources")[0];
        Assert.Equal(("String", "text", "Hello"), (caption.GetProperty("typeName").GetString(), caption.GetProperty("previewKind").GetString(), caption.GetProperty("preview").GetString()));
        JsonElement accent = scopes[3].GetProperty("resources")[0];
        Assert.Equal("#FF2E8B57", accent.GetProperty("preview").GetString());
        Assert.False(accent.TryGetProperty("componentId", out _));
        Assert.Equal(Path.GetFullPath(AppPath), accent.GetProperty("definition").GetProperty("path").GetString());
        Assert.Equal(8, accent.GetProperty("definition").GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task AnApplicationBrushAppliesAndRenamesWithAppXamlAsOneUndoStep()
    {
        // The drop finds App.xaml's brush from the Button.
        string button = await ButtonId();
        Assert.Equal("Background", (await designer.Request("resource/apply", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{button}}}","key":"Accent"}""")).GetProperty("propertyName").GetString());
        string view = await Text();
        Assert.Contains("BorderBrush=\"{StaticResource Accent}\" Background=\"{StaticResource Accent}\">", view, StringComparison.Ordinal);

        // A rename: App.xaml's key and both of the document's references, each file one minimal edit.
        string app = await File.ReadAllTextAsync(AppPath);
        JsonElement result = await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"oldKey":"Accent","newKey":"Brand"}""");
        Assert.Equal(2, result.GetProperty("references").GetInt32());
        Assert.Equal([Path.GetFullPath(AppPath)], result.GetProperty("files").EnumerateArray().Select(f => f.GetString()!));
        Assert.Equal(app.Replace("x:Key=\"Accent\"", "x:Key=\"Brand\"", StringComparison.Ordinal), await File.ReadAllTextAsync(AppPath));
        Assert.Equal(view.Replace("{StaticResource Accent}", "{StaticResource Brand}", StringComparison.Ordinal), await Text());

        // Deleting it counts the references in every file of the scope.
        JsonElement refused = await designer.Request("resource/delete", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"key":"Brand"}""");
        Assert.Equal(2, refused.GetProperty("references").GetInt32());
        Assert.False(refused.GetProperty("deleted").GetBoolean());

        // One undo takes back both files (Phase 16g's compound undo).
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(view, await Text());
        Assert.Equal(app, await File.ReadAllTextAsync(AppPath));
    }

    [Fact]
    public async Task AStepChangesAtMostOneOtherFileAndMayChangeOnlyThatFile()
    {
        string app = await File.ReadAllTextAsync(AppPath);
        string brushes = await File.ReadAllTextAsync(BrushesPath);
        string view = await Text();

        // Shared is referenced in Brushes.xaml: a rename would change App.xaml and Brushes.xaml, and is refused.
        Assert.Equal(-32600, await designer.ErrorOf("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"oldKey":"Shared","newKey":"Common"}"""));
        Assert.Equal(app, await File.ReadAllTextAsync(AppPath));
        Assert.Equal(brushes, await File.ReadAllTextAsync(BrushesPath));

        // Lonely is referenced nowhere: App.xaml alone changes, as a step of the document with no text change of its own,
        // which undo takes back.
        JsonElement result = await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"oldKey":"Lonely","newKey":"Single"}""");
        Assert.Equal(0, result.GetProperty("references").GetInt32());
        Assert.Equal(app.Replace("x:Key=\"Lonely\"", "x:Key=\"Single\"", StringComparison.Ordinal), await File.ReadAllTextAsync(AppPath));
        Assert.Equal(view, await Text());
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(app, await File.ReadAllTextAsync(AppPath));

        // Redo makes it again.
        await designer.Request("redo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("x:Key=\"Single\"", await File.ReadAllTextAsync(AppPath), StringComparison.Ordinal);
        Assert.Equal(view, await Text());
    }

    // Phase 16h with Phase 16s: a step that changes only App.xaml leaves the document's text as it was, so an
    // update the IDE computed before the steps is rebased through the document's own step and the file-only one alike.
    [Fact]
    public async Task AnUpdateFromBeforeAFileOnlyStepIsRebasedThroughTheStepsBeforeIt()
    {
        string before = await Text();
        string button = await ButtonId();
        await designer.Request("resource/apply", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{button}}}","key":"Accent"}""");
        string applied = await Text();
        Assert.NotEqual(before, applied);

        // Lonely is referenced nowhere: App.xaml alone changes, the document's text stays.
        await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"oldKey":"Lonely","newKey":"Single"}""");
        Assert.Equal(applied, await Text());

        // Typing computed against the text before both steps, away from the drop: both stand.
        string typed = before.Replace("Canvas.Left=\"10\"", "Canvas.Left=\"20\"", StringComparison.Ordinal);
        Assert.NotEqual(before, typed);
        JsonElement result = await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(typed)}}},"baseHash":"{{{Hash(before)}}}"}""");
        Assert.True(result.GetProperty("rebased").GetBoolean());
        string expected = applied.Replace("Canvas.Left=\"10\"", "Canvas.Left=\"20\"", StringComparison.Ordinal);
        Assert.Equal(expected, result.GetProperty("text").GetString()!.ReplaceLineEndings("\n"));
        Assert.Equal(expected, await Text());
        Assert.Contains("x:Key=\"Single\"", await File.ReadAllTextAsync(AppPath), StringComparison.Ordinal);

        // Typing against the rebased text, after another file-only step, is taken as it is.
        await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"oldKey":"Single","newKey":"Alone"}""");
        string again = expected.Replace("Width=\"100\"", "Width=\"120\"", StringComparison.Ordinal);
        JsonElement taken = await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(again)}}},"baseHash":"{{{Hash(expected)}}}"}""");
        Assert.False(taken.TryGetProperty("stale", out _));
        Assert.False(taken.TryGetProperty("dropped", out _));
        Assert.Equal(again, await Text());
    }

    private static string Hash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    // Phase 16g in an IDE host: App.xaml is read from the IDE's (unsaved) buffer and the rename goes there, with the
    // document's edits, as one IDE undo step; nothing is written on disk.
    [Fact]
    public async Task InAnIdeHostARenameEditsTheBufferWithTheDocumentAsOneStep()
    {
        string disk = await File.ReadAllTextAsync(AppPath);
        string buffer = disk.Replace("<SolidColorBrush x:Key=\"Lonely\" Color=\"Plum\"/>", "<SolidColorBrush x:Key=\"Lonely\" Color=\"Plum\"/>\n                    <SolidColorBrush x:Key=\"Unsaved\" Color=\"Red\"/>", StringComparison.Ordinal);
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, new Dictionary<string, string> { [AppPath] = buffer });
        string view = await Text();

        // An IDE that refuses the edit: nothing changes, the document's part neither.
        ide.Refuse = "The buffer changed.";
        Assert.Equal(-32600, await designer.ErrorOf("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"oldKey":"Accent","newKey":"Brand"}"""));
        Assert.Equal(view, await Text());
        Assert.Equal(disk, await File.ReadAllTextAsync(AppPath));
        ide.Refuse = null;

        JsonElement result = await designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"oldKey":"Accent","newKey":"Brand"}""");
        Assert.Equal(1, result.GetProperty("references").GetInt32());
        Assert.Equal(disk, await File.ReadAllTextAsync(AppPath));
        Assert.Contains(Path.GetFullPath(AppPath), ide.Reads);

        Assert.Equal(2, ide.Edits.Count);
        JsonElement edit = ide.Edits[1];
        Assert.Equal(Path.GetFullPath(AppPath), edit.GetProperty("path").GetString());
        string after = Apply(buffer, edit.GetProperty("edits"));
        Assert.Equal(buffer.Replace("x:Key=\"Accent\"", "x:Key=\"Brand\"", StringComparison.Ordinal), after);
        Assert.Equal(view.Replace("{StaticResource Accent}", "{StaticResource Brand}", StringComparison.Ordinal), Apply(view, edit.GetProperty("documentEdits")));
        Assert.Equal(await Text(), Apply(view, edit.GetProperty("documentEdits")));

        // The buffer's own key is listed: the tree reads the buffer too.
        JsonElement[] scopes = [.. (await designer.Request("resource/tree", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("scopes").EnumerateArray()];
        Assert.Contains(scopes.Single(s => s.GetProperty("kind").GetString() == "application").GetProperty("resources").EnumerateArray(), r => r.GetProperty("key").GetString() == "Unsaved");
    }

    // Final review fix: in an IDE host, a dictionary the IDE does not have open is read from disk. When that read fails
    // (here invalid UTF-8), the tree lists the rest without it, as standalone does; a rename or delete is refused naming
    // the file (its references could not be updated or counted). A failure of the IDE itself still fails the request.
    [Fact]
    public async Task InAnIdeHostAnUnreadableDictionaryIsSkippedByTheTreeAndRefusesARenameOrDelete()
    {
        await File.WriteAllBytesAsync(BrushesPath, [.. System.Text.Encoding.UTF8.GetBytes("<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">"), 0xC3, 0x28, .. System.Text.Encoding.UTF8.GetBytes("</ResourceDictionary>")]);
        string app = await File.ReadAllTextAsync(AppPath);
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, new Dictionary<string, string> { [AppPath] = app });
        string view = await Text();

        JsonElement[] scopes = [.. (await designer.Request("resource/tree", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("scopes").EnumerateArray()];
        Assert.Equal(["document", "dictionary", "application"], scopes.Select(s => s.GetProperty("kind").GetString()));
        Assert.Equal(["This document", "Local.xaml", "Application"], scopes.Select(s => s.GetProperty("name").GetString()));
        Assert.Contains(Path.GetFullPath(BrushesPath), ide.Reads);

        // Lonely is referenced nowhere, but Brushes.xaml could not be searched: refused, nothing changes.
        var renamed = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"oldKey":"Lonely","newKey":"Single"}"""));
        Assert.Contains("Brushes.xaml", Peer.MessageOf(renamed), StringComparison.Ordinal);
        var deleted = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("resource/delete", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"key":"Lonely","force":true}"""));
        Assert.Contains("Brushes.xaml", Peer.MessageOf(deleted), StringComparison.Ordinal);
        Assert.Empty(ide.Edits);
        Assert.Equal(app, await File.ReadAllTextAsync(AppPath));
        Assert.Equal(view, await Text());

        // The IDE answering its read with an error fails the tree and a rename alike (not the unreadable-file refusal).
        ide.ErrorFor = "host/readFile";
        var tree = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("resource/tree", $$$"""{"documentId":{{{documentId}}}}"""));
        Assert.Contains("could not be opened", Peer.MessageOf(tree), StringComparison.Ordinal);
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("resource/rename", $$$"""{"documentId":{{{documentId}}},"scope":{{{JsonSerializer.Serialize(AppPath)}}},"oldKey":"Lonely","newKey":"Single"}"""));
        Assert.DoesNotContain("Brushes.xaml", Peer.MessageOf(failed), StringComparison.Ordinal);
        Assert.Empty(ide.Edits);
        Assert.Equal(app, await File.ReadAllTextAsync(AppPath));
    }

    private static string Apply(string text, JsonElement edits)
    {
        foreach (JsonElement e in edits.EnumerateArray())
        {
            int start = e.GetProperty("start").GetInt32();
            text = text[..start] + e.GetProperty("newText").GetString() + text[(start + e.GetProperty("length").GetInt32())..];
        }

        return text;
    }

    private static async Task BuildAsync(string project)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in new[] { "build", project, "-c", "Debug", "-nologo", "-v:q" })
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"dotnet build failed:\n{await output}\n{await errors}");
    }
}
