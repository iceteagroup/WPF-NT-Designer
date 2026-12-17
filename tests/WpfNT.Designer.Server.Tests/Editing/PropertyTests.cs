// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 7 over the protocol: the property grid sets Margin, alignment and Grid placement as minimal source edits;
/// events create a handler stub in the x:Class code-behind and wire it.
/// </summary>
public sealed class PropertyTests : IAsyncLifetime
{
    private const string View = """
        <UserControl x:Class="Sample.Views.MainView"
                     xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     Width="400" Height="300">
            <Grid x:Name="grid">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="100"/>
                    <ColumnDefinition/>
                </Grid.ColumnDefinitions>
                <Button x:Name="ok" Content="OK" Width="80" Height="24"/>
            </Grid>
        </UserControl>
        """;

    private const string Code = """
        using System.Windows;
        using System.Windows.Controls;

        namespace Sample.Views;

        public partial class MainView : UserControl
        {
            public MainView()
            {
                InitializeComponent();
            }
        }
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-props-").FullName;
    private readonly List<(string Method, JsonElement Params)> notifications = [];
    private string file = null!;
    private TestServer server = null!;
    private TestClient client = null!;
    private int documentId;
    private int nextId = 10;

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "MainView.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(file + ".cs", Code.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
        client = await server.ConnectAsync();
        await client.InitializeAsync();
        documentId = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).Result.GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    // e0 UserControl, e1 Grid, e2 Grid.ColumnDefinitions, e3/e4 ColumnDefinition, e5 Button.
    private async Task<(JsonElement Result, JsonElement? Error)> Request(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        while (true)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync();
            if (type != WebSocketMessageType.Text)
            {
                continue;
            }

            JsonElement message = JsonDocument.Parse(data).RootElement.Clone();
            if (message.TryGetProperty("method", out JsonElement m))
            {
                notifications.Add((m.GetString()!, message.GetProperty("params")));
                continue;
            }

            if (message.GetProperty("id").GetInt32() == id)
            {
                return message.TryGetProperty("error", out JsonElement error) ? (default, error) : (message.GetProperty("result"), null);
            }
        }
    }

    private async Task<string> Saved()
    {
        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        return (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n");
    }

    [Fact]
    public async Task ListsPropertiesWithSourcesAndEvents()
    {
        (JsonElement result, _) = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"]}""");
        JsonElement[] properties = [.. result.GetProperty("properties").EnumerateArray()];
        JsonElement width = properties.Single(p => p.GetProperty("name").GetString() == "Width");
        Assert.Equal("80", width.GetProperty("displayValue").GetString());
        Assert.Equal("local", width.GetProperty("valueSource").GetString());
        Assert.Equal("Layout", width.GetProperty("category").GetString());
        Assert.Contains(properties, p => p.GetProperty("name").GetString() == "Grid.Column" && p.GetProperty("valueSource").GetString() == "default");
        Assert.Contains(properties, p => p.GetProperty("name").GetString() == "HorizontalAlignment" && p.GetProperty("standardValues").GetArrayLength() == 4);
        Assert.Contains(result.GetProperty("events").EnumerateArray(), e => e.GetProperty("name").GetString() == "Click");

        // The grid's header names the component; an unset TabIndex (int.MaxValue in WPF) shows as empty.
        Assert.Equal("ok (Button)", result.GetProperty("title").GetString());
        JsonElement tabIndex = properties.Single(p => p.GetProperty("name").GetString() == "TabIndex");
        Assert.Equal("default", tabIndex.GetProperty("valueSource").GetString());
        Assert.False(tabIndex.TryGetProperty("displayValue", out JsonElement shown) && shown.ValueKind == JsonValueKind.String);
        (JsonElement two, _) = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5","e1"]}""");
        Assert.Equal("2 controls", two.GetProperty("title").GetString());
    }

    // Phase 16p: "Set Design-Time Value" writes d:Name (declaring d and mc, d ignorable) and leaves the real value; the
    // grid then lists the design-time value beside the real one, for its marker.
    [Fact]
    public async Task SetDesignTimeValueWritesTheDesignAttributeWithTheNamespaces()
    {
        // A TextBlock (e6) from the toolbox, then its design-time text.
        (_, JsonElement? added) = await Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:TextBlock","parentId":"e1","bounds":{"x":0,"y":40,"width":80,"height":20}}""");
        Assert.Null(added);
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"Text","text":"Sample text","designTime":true}""");
        Assert.Matches("<TextBlock [^>]*Text=\"TextBlock\"[^>]* d:Text=\"Sample text\"/>", await Saved());
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.DoesNotContain("TextBlock", await Saved(), StringComparison.Ordinal);
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Content","text":"Sample","designTime":true}""");
        string saved = await Saved();
        Assert.StartsWith("""
            <UserControl x:Class="Sample.Views.MainView"
                         xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                         xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                         mc:Ignorable="d"
                         Width="400" Height="300">
            """, saved, StringComparison.Ordinal);
        Assert.Contains("<Button x:Name=\"ok\" Content=\"OK\" Width=\"80\" Height=\"24\" d:Content=\"Sample\"/>", saved, StringComparison.Ordinal);

        (JsonElement result, _) = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"]}""");
        JsonElement content = result.GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Content");
        Assert.Equal("OK", content.GetProperty("displayValue").GetString()); // the real value, which the editor edits
        Assert.Equal("Sample", content.GetProperty("designTimeValue").GetString());
        JsonElement width = result.GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Width");
        Assert.False(width.TryGetProperty("designTimeValue", out _));

        // Changing it edits the same attribute; clearing it removes only that attribute; one undo step each.
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Content","text":"Other","designTime":true}""");
        Assert.Contains("Content=\"OK\" Width=\"80\" Height=\"24\" d:Content=\"Other\"/>", await Saved(), StringComparison.Ordinal);
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Content","designTime":true}""");
        Assert.Contains("<Button x:Name=\"ok\" Content=\"OK\" Width=\"80\" Height=\"24\"/>", await Saved(), StringComparison.Ordinal);
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("d:Content=\"Other\"", await Saved(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MarginAlignmentAndGridPlacementWriteTheSource()
    {
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Margin","text":"10,5,0,0"}""");
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"HorizontalAlignment","text":"Left"}""");
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Grid.Column","value":1}""");
        Assert.Contains("<Button x:Name=\"ok\" Content=\"OK\" Width=\"80\" Height=\"24\" Margin=\"10,5,0,0\" HorizontalAlignment=\"Left\" Grid.Column=\"1\"/>", await Saved(), StringComparison.Ordinal);

        // Reset removes the attribute; one undo step per change.
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Margin"}""");
        Assert.Contains("<Button x:Name=\"ok\" Content=\"OK\" Width=\"80\" Height=\"24\" HorizontalAlignment=\"Left\" Grid.Column=\"1\"/>", await Saved(), StringComparison.Ordinal);
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("Margin=\"10,5,0,0\"", await Saved(), StringComparison.Ordinal);

        (_, JsonElement? error) = await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Width","text":"wide"}""");
        Assert.Contains("'wide' is not a valid Double for Width", error!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileThatAConverterCannotOpenIsRefusedAndTheDesignerKeepsWorking()
    {
        // Phase 15e: Cursor's converter opens .cur files; a missing one threw FileNotFoundException (an IOException), which
        // once ended the surface host silently.
        (_, JsonElement? error) = await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Cursor","text":"missing.cur"}""");
        Assert.Contains("'missing.cur' is not a valid Cursor for Cursor", error!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);

        // The surface host is still there: the next edit works.
        (_, JsonElement? next) = await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Width","text":"90"}""");
        Assert.Null(next);
        Assert.Contains("Width=\"90\"", await Saved(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGradientIsWrittenAsAPropertyElementAndReadBack()
    {
        const string Gradient = "<LinearGradientBrush StartPoint=\"0,0.5\" EndPoint=\"1,0.5\">\n    <GradientStop Color=\"#FFFF0000\" Offset=\"0\"/>\n    <GradientStop Color=\"Blue\" Offset=\"1\"/>\n</LinearGradientBrush>";
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Background","text":"Red"}""");
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Background","markup":{{{JsonSerializer.Serialize(Gradient)}}}}""");
        string expected = """
                    <Button x:Name="ok" Content="OK" Width="80" Height="24">
                        <Button.Background>
                            <LinearGradientBrush StartPoint="0,0.5" EndPoint="1,0.5">
                                <GradientStop Color="#FFFF0000" Offset="0"/>
                                <GradientStop Color="Blue" Offset="1"/>
                            </LinearGradientBrush>
                        </Button.Background>
                    </Button>
            """;
        Assert.Contains(expected.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);

        // The grid gets the markup back (dedented) to show and edit the gradient.
        (JsonElement list, _) = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"]}""");
        JsonElement row = list.GetProperty("properties").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "Background");
        Assert.Equal(Gradient, row.GetProperty("markup").GetString());
        Assert.Equal("local", row.GetProperty("valueSource").GetString());

        // A colour replaces the property element; reset removes it; each is one undo step.
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Background","text":"Green"}""");
        Assert.Contains("<Button x:Name=\"ok\" Content=\"OK\" Width=\"80\" Height=\"24\" Background=\"Green\"/>", await Saved(), StringComparison.Ordinal);
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains(expected.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"],"name":"Background"}""");
        Assert.Contains("<Button x:Name=\"ok\" Content=\"OK\" Width=\"80\" Height=\"24\"/>\n    </Grid>", await Saved(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreatingAnEventHandlerAddsAStubAndWiresIt()
    {
        (JsonElement result, _) = await Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e5","name":"Click"}""");
        Assert.Equal("ok_Click", result.GetProperty("handler").GetString());
        Assert.Equal(file + ".cs", result.GetProperty("codePath").GetString());

        string code = (await File.ReadAllTextAsync(file + ".cs")).ReplaceLineEndings("\n");
        Assert.Equal(Code.ReplaceLineEndings("\n").Replace("""
                    InitializeComponent();
                }
            }
            """.ReplaceLineEndings("\n"), """
                    InitializeComponent();
                }

                private void ok_Click(object sender, RoutedEventArgs e)
                {
                }
            }
            """.ReplaceLineEndings("\n"), StringComparison.Ordinal), code);
        Assert.Equal(13, result.GetProperty("line").GetInt32());
        Assert.Equal(18, result.GetProperty("column").GetInt32());
        Assert.Contains(notifications, n => n.Method == "document/sourceChanged" && n.Params.GetProperty("path").GetString() == file + ".cs");
        Assert.Contains("<Button x:Name=\"ok\" Content=\"OK\" Width=\"80\" Height=\"24\" Click=\"ok_Click\"/>", await Saved(), StringComparison.Ordinal);

        // Again: the existing handler is reused, nothing is duplicated.
        (JsonElement again, _) = await Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e5","name":"Click"}""");
        Assert.Equal(13, again.GetProperty("line").GetInt32());
        Assert.Equal(code, (await File.ReadAllTextAsync(file + ".cs")).ReplaceLineEndings("\n"));

        (JsonElement listed, _) = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5"]}""");
        Assert.Contains(listed.GetProperty("events").EnumerateArray(), e => e.GetProperty("name").GetString() == "Click" && e.GetProperty("handler").GetString() == "ok_Click");
    }

    [Fact]
    public async Task ViewCodeFindsTheClassOrAHandlerInTheCodeBehind()
    {
        (JsonElement view, _) = await Request("code/locate", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(file + ".cs", view.GetProperty("path").GetString());
        Assert.Equal((6, 22), (view.GetProperty("line").GetInt32(), view.GetProperty("column").GetInt32()));
        Assert.False(view.TryGetProperty("text", out _));

        await Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e5","name":"Click"}""");
        (JsonElement handler, _) = await Request("code/locate", $$$"""{"documentId":{{{documentId}}},"handler":"ok_Click","includeText":true}""");
        Assert.Equal((13, 18), (handler.GetProperty("line").GetInt32(), handler.GetProperty("column").GetInt32()));
        Assert.Equal((await File.ReadAllTextAsync(file + ".cs")).ReplaceLineEndings("\n"), handler.GetProperty("text").GetString()!.ReplaceLineEndings("\n"));
    }

    // Phase 16q: a Visual Basic code-behind, the project's root namespace left out of the file as VB projects do.
    private const string VbCode = """
        Imports System.Windows.Controls

        Partial Public Class VbView
            Inherits UserControl

            Public Sub New()
                InitializeComponent()
            End Sub
        End Class
        """;

    [Fact]
    public async Task AVisualBasicCodeBehindGetsAnExactStub()
    {
        string vb = Path.Combine(dir, "VbView.xaml");
        await File.WriteAllTextAsync(vb, View.Replace("Sample.Views.MainView", "Sample.Views.VbView", StringComparison.Ordinal).ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(vb + ".vb", VbCode.ReplaceLineEndings("\n"));
        // The project imports System.Windows for every file, as WPF's Visual Basic template does.
        await File.WriteAllTextAsync(Path.Combine(dir, "Sample.vbproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><RootNamespace>Sample</RootNamespace></PropertyGroup>
              <ItemGroup><Import Include="System.Windows" /></ItemGroup>
            </Project>
            """);
        int vbDocument = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(vb)}}}}""")).Result.GetProperty("documentId").GetInt32();

        (JsonElement result, JsonElement? error) = await Request("event/create", $$$"""{"documentId":{{{vbDocument}}},"componentId":"e5","name":"Click"}""");
        Assert.Null(error);
        Assert.Equal("ok_Click", result.GetProperty("handler").GetString());
        Assert.Equal(vb + ".vb", result.GetProperty("codePath").GetString());
        Assert.Equal("""
            Imports System.Windows.Controls

            Partial Public Class VbView
                Inherits UserControl

                Public Sub New()
                    InitializeComponent()
                End Sub

                Private Sub ok_Click(sender As Object, e As RoutedEventArgs)

                End Sub
            End Class
            """.ReplaceLineEndings("\n"), (await File.ReadAllTextAsync(vb + ".vb")).ReplaceLineEndings("\n"));
        Assert.Equal((10, 17), (result.GetProperty("line").GetInt32(), result.GetProperty("column").GetInt32()));

        // Wired through the XAML attribute (no Handles clause), and found again ignoring case, as Visual Basic does.
        (JsonElement text, _) = await Request("document/text", $$$"""{"documentId":{{{vbDocument}}}}""");
        Assert.Contains("Click=\"ok_Click\"", text.GetProperty("text").GetString(), StringComparison.Ordinal);
        (JsonElement again, _) = await Request("event/create", $$$"""{"documentId":{{{vbDocument}}},"componentId":"e5","name":"Click","handler":"OK_CLICK"}""");
        Assert.Equal(10, again.GetProperty("line").GetInt32());
        Assert.DoesNotContain("OK_CLICK(", await File.ReadAllTextAsync(vb + ".vb"), StringComparison.Ordinal);
        (JsonElement located, _) = await Request("code/locate", $$$"""{"documentId":{{{vbDocument}}},"handler":"ok_Click"}""");
        Assert.Equal((vb + ".vb", 10, 17), (located.GetProperty("path").GetString(), located.GetProperty("line").GetInt32(), located.GetProperty("column").GetInt32()));
    }

    [Fact]
    public async Task AGenericEventArgsTypeIsWrittenInEachLanguagesSyntax()
    {
        // Slider.ValueChanged: RoutedPropertyChangedEventArgs<double> in C#, RoutedPropertyChangedEventArgs(Of Double) in VB.
        string slider = View.Replace("""<Button x:Name="ok" Content="OK" Width="80" Height="24"/>""", """<Slider x:Name="level" Width="80"/>""", StringComparison.Ordinal);
        await File.WriteAllTextAsync(file, slider.ReplaceLineEndings("\n"));
        int cs = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).Result.GetProperty("documentId").GetInt32();
        (_, JsonElement? error) = await Request("document/update", $$$"""{"documentId":{{{cs}}},"text":{{{JsonSerializer.Serialize(slider.ReplaceLineEndings("\n"))}}}}""");
        Assert.Null(error);
        (_, error) = await Request("event/create", $$$"""{"documentId":{{{cs}}},"componentId":"e5","name":"ValueChanged"}""");
        Assert.Null(error);
        Assert.Contains("    private void level_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)\n", (await File.ReadAllTextAsync(file + ".cs")).ReplaceLineEndings("\n"), StringComparison.Ordinal);

        string vb = Path.Combine(dir, "VbSlider.xaml");
        await File.WriteAllTextAsync(vb, slider.Replace("Sample.Views.MainView", "Sample.Views.VbView", StringComparison.Ordinal).ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(vb + ".vb", VbCode.ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(Path.Combine(dir, "Sample.vbproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup><Import Include="System.Windows" /></ItemGroup>
            </Project>
            """);
        int vbDocument = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(vb)}}}}""")).Result.GetProperty("documentId").GetInt32();
        (_, error) = await Request("event/create", $$$"""{"documentId":{{{vbDocument}}},"componentId":"e5","name":"ValueChanged"}""");
        Assert.Null(error);
        Assert.Contains("    Private Sub level_ValueChanged(sender As Object, e As RoutedPropertyChangedEventArgs(Of Double))\n", (await File.ReadAllTextAsync(vb + ".vb")).ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Phase 16n: the Properties window

    // e0 UserControl, e1 UserControl.Resources, e2 SolidColorBrush, e3 StackPanel, e4 Button, e5 ListBox, e6 Border.
    private const string Window = """
        <UserControl x:Class="Sample.Views.MainView"
                     xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     Width="400" Height="300" FontSize="20">
            <UserControl.Resources>
                <SolidColorBrush x:Key="Accent" Color="Red"/>
            </UserControl.Resources>
            <StackPanel>
                <Button Content="OK" Background="{StaticResource Accent}" BorderBrush="{x:Null}"/>
                <ListBox/>
                <Border Width="50" Height="50"/>
            </StackPanel>
        </UserControl>
        """;

    private async Task Load(string text)
    {
        (_, JsonElement? error) = await Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(text.ReplaceLineEndings("\n"))}}}}""");
        Assert.Null(error);
    }

    private async Task<JsonElement[]> Properties(string id)
    {
        (JsonElement result, JsonElement? error) = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{id}}}"]}""");
        Assert.Null(error);
        return [.. result.GetProperty("properties").EnumerateArray()];
    }

    private static JsonElement Row(JsonElement[] rows, string name) => rows.Single(r => r.GetProperty("name").GetString() == name);

    private async Task<JsonElement?> Set(string id, string name, string? text)
    {
        (_, JsonElement? error) = await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{id}}}"],"name":"{{{name}}}","text":{{{JsonSerializer.Serialize(text)}}}}""");
        return error;
    }

    [Fact]
    public async Task TheNameBoxWritesXName()
    {
        await Load(Window);
        Assert.Null(await Set("e4", "Name", "save"));
        Assert.Contains("<Button x:Name=\"save\" Content=\"OK\"", await Saved(), StringComparison.Ordinal);

        // The header's type and name.
        (JsonElement list, _) = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e4"]}""");
        Assert.Equal("Button", list.GetProperty("typeName").GetString());
        Assert.Equal("save", list.GetProperty("componentName").GetString());

        // Renaming keeps x:Name; an existing Name attribute stays Name; an invalid name is refused; empty removes it.
        Assert.Null(await Set("e4", "Name", "store"));
        Assert.Contains("<Button x:Name=\"store\" Content=\"OK\"", await Saved(), StringComparison.Ordinal);
        await Load(Window.Replace("<ListBox/>", "<ListBox Name=\"items\"/>", StringComparison.Ordinal));
        Assert.Null(await Set("e5", "Name", "entries"));
        Assert.Contains("<ListBox Name=\"entries\"/>", await Saved(), StringComparison.Ordinal);
        JsonElement? invalid = await Set("e6", "Name", "1st box");
        Assert.Contains("is not a valid name", invalid!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Null(await Set("e5", "Name", string.Empty));
        Assert.Contains("<ListBox/>", await Saved(), StringComparison.Ordinal);

        // Several elements: no type in the header, and they cannot share a name.
        (JsonElement two, _) = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e4","e6"]}""");
        Assert.False(two.TryGetProperty("typeName", out _));
        (_, JsonElement? shared) = await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e4","e6"],"name":"Name","text":"same"}""");
        Assert.NotNull(shared);
    }

    [Fact]
    public async Task ConvertToLocalValueWritesTheCurrentValue()
    {
        await Load(Window);
        Assert.Equal("expression", Row(await Properties("e4"), "Background").GetProperty("valueSource").GetString());
        (_, JsonElement? error) = await Request("property/convertToLocal", $$$"""{"documentId":{{{documentId}}},"componentIds":["e4"],"name":"Background"}""");
        Assert.Null(error);
        Assert.Contains("<Button Content=\"OK\" Background=\"#FFFF0000\" BorderBrush=\"{x:Null}\"/>", await Saved(), StringComparison.Ordinal);
        JsonElement background = Row(await Properties("e4"), "Background");
        Assert.Equal("local", background.GetProperty("valueSource").GetString());

        // One undo step; a value without a text form (a gradient) is refused and nothing changes.
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("Background=\"{StaticResource Accent}\"", await Saved(), StringComparison.Ordinal);
        await Load(Window.Replace("<SolidColorBrush x:Key=\"Accent\" Color=\"Red\"/>", "<LinearGradientBrush x:Key=\"Accent\"/>", StringComparison.Ordinal));
        (_, JsonElement? refused) = await Request("property/convertToLocal", $$$"""{"documentId":{{{documentId}}},"componentIds":["e4"],"name":"Background"}""");
        Assert.Contains("has no text form", refused!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("Background=\"{StaticResource Accent}\"", await Saved(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASystemResourceIsWrittenAsExactXaml()
    {
        await Load(Window);
        (JsonElement result, _) = await Request("binding/resources", $$$"""{"documentId":{{{documentId}}},"componentId":"e6","propertyName":"Background","includeSystem":true}""");
        JsonElement[] resources = [.. result.GetProperty("resources").EnumerateArray()];
        // The keyed brush first, then the system brushes (and nothing that is not a brush).
        Assert.Equal("Accent", resources[0].GetProperty("key").GetString());
        JsonElement control = resources.Single(r => r.GetProperty("key").GetString() == "SystemColors.ControlBrushKey");
        Assert.True(control.GetProperty("isSystem").GetBoolean());
        Assert.Equal("SolidColorBrush", control.GetProperty("typeName").GetString());
        Assert.Equal("{DynamicResource {x:Static SystemColors.ControlBrushKey}}", control.GetProperty("markup").GetString());
        Assert.DoesNotContain(resources, r => r.GetProperty("key").GetString()!.EndsWith("ColorKey", StringComparison.Ordinal));
        Assert.DoesNotContain(resources, r => r.GetProperty("key").GetString()!.StartsWith("SystemFonts.", StringComparison.Ordinal));
        // Without includeSystem, only the keyed resources.
        (JsonElement keyed, _) = await Request("binding/resources", $$$"""{"documentId":{{{documentId}}},"componentId":"e6","propertyName":"Background"}""");
        Assert.Single(keyed.GetProperty("resources").EnumerateArray());

        // Fonts and sizes fit their own properties.
        (JsonElement sizes, _) = await Request("binding/resources", $$$"""{"documentId":{{{documentId}}},"componentId":"e4","propertyName":"FontSize","includeSystem":true}""");
        Assert.Contains(sizes.GetProperty("resources").EnumerateArray(), r => r.GetProperty("key").GetString() == "SystemFonts.MessageFontSizeKey");

        Assert.Null(await Set("e6", "Background", control.GetProperty("markup").GetString()));
        Assert.Contains("<Border Width=\"50\" Height=\"50\" Background=\"{DynamicResource {x:Static SystemColors.ControlBrushKey}}\"/>", await Saved(), StringComparison.Ordinal);
        Assert.Equal("expression", Row(await Properties("e6"), "Background").GetProperty("valueSource").GetString());
    }

    [Fact]
    public async Task TransformsAreWrittenAndReadBackWithoutReordering()
    {
        await Load(Window);
        Assert.Equal("Transform", Row(await Properties("e6"), "RenderTransform").GetProperty("category").GetString());
        Assert.Equal("Transform", Row(await Properties("e6"), "LayoutTransform").GetProperty("category").GetString());

        // No transform yet: Visual Studio's group, in its order.
        (_, JsonElement? error) = await Request("property/setTransform", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"RenderTransform","values":[{"name":"RotateTransform.Angle","text":"45"}]}""");
        Assert.Null(error);
        Assert.Contains("""
                    <Border Width="50" Height="50">
                        <Border.RenderTransform>
                            <TransformGroup>
                                <ScaleTransform/>
                                <SkewTransform/>
                                <RotateTransform Angle="45"/>
                                <TranslateTransform/>
                            </TransformGroup>
                        </Border.RenderTransform>
                    </Border>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);

        // Edited in place; the default removes the attribute.
        await Request("property/setTransform", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"RenderTransform","values":[{"name":"ScaleTransform.ScaleX","text":"-1"},{"name":"RotateTransform.Angle","text":"0"}]}""");
        Assert.Contains("""
                            <TransformGroup>
                                <ScaleTransform ScaleX="-1"/>
                                <SkewTransform/>
                                <RotateTransform/>
                                <TranslateTransform/>
                            </TransformGroup>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);
        JsonElement row = Row(await Properties("e6"), "RenderTransform");
        Assert.StartsWith("<TransformGroup>", row.GetProperty("markup").GetString(), StringComparison.Ordinal);

        // A group in another order keeps it: values in place, a missing transform after the others.
        await Load(Window.Replace("<Border Width=\"50\" Height=\"50\"/>", """
            <Border Width="50" Height="50">
                        <Border.RenderTransform>
                            <TransformGroup>
                                <TranslateTransform X="5"/>
                                <RotateTransform Angle="10"/>
                            </TransformGroup>
                        </Border.RenderTransform>
                    </Border>
            """, StringComparison.Ordinal));
        await Request("property/setTransform", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"RenderTransform","values":[{"name":"RotateTransform.Angle","text":"30"},{"name":"ScaleTransform.ScaleY","text":"2"}]}""");
        Assert.Contains("""
                            <TransformGroup>
                                <TranslateTransform X="5"/>
                                <RotateTransform Angle="30"/>
                                <ScaleTransform ScaleY="2"/>
                            </TransformGroup>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);

        // A single transform: its own values in place; another kind makes a group with it first.
        await Load(Window.Replace("<Border Width=\"50\" Height=\"50\"/>", """
            <Border Width="50" Height="50">
                        <Border.LayoutTransform>
                            <RotateTransform Angle="90"/>
                        </Border.LayoutTransform>
                    </Border>
            """, StringComparison.Ordinal));
        await Request("property/setTransform", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"LayoutTransform","values":[{"name":"RotateTransform.Angle","text":"180"}]}""");
        Assert.Contains("""
                        <Border.LayoutTransform>
                            <RotateTransform Angle="180"/>
                        </Border.LayoutTransform>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);
        await Request("property/setTransform", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"LayoutTransform","values":[{"name":"TranslateTransform.X","text":"7"}]}""");
        Assert.Contains("""
                        <Border.LayoutTransform>
                            <TransformGroup>
                                <RotateTransform Angle="180"/>
                                <TranslateTransform X="7"/>
                            </TransformGroup>
                        </Border.LayoutTransform>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);

        (_, JsonElement? refused) = await Request("property/setTransform", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"Width","values":[{"name":"RotateTransform.Angle","text":"1"}]}""");
        Assert.NotNull(refused);
    }

    [Fact]
    public async Task NewToolTipWritesAPropertyElement()
    {
        await Load(Window);
        JsonElement tooltip = Row(await Properties("e4"), "ToolTip");
        Assert.True(tooltip.GetProperty("canCreate").GetBoolean());
        (JsonElement types, _) = await Request("property/newTypes", $$$"""{"documentId":{{{documentId}}},"componentId":"e4","name":"ToolTip"}""");
        JsonElement first = types.GetProperty("types")[0];
        Assert.Equal("ToolTip", first.GetProperty("name").GetString());

        (_, JsonElement? error) = await Request("property/new", $$$"""{"documentId":{{{documentId}}},"componentIds":["e4"],"name":"ToolTip","typeId":{{{JsonSerializer.Serialize(first.GetProperty("typeId").GetString())}}}}""");
        Assert.Null(error);
        Assert.Contains("""
                    <Button Content="OK" Background="{StaticResource Accent}" BorderBrush="{x:Null}">
                        <Button.ToolTip>
                            <ToolTip/>
                        </Button.ToolTip>
                    </Button>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);

        // The row names the object, whose properties are sub-rows (the object's own component id).
        tooltip = Row(await Properties("e4"), "ToolTip");
        Assert.Equal("ToolTip", tooltip.GetProperty("objectType").GetString());
        string objectId = tooltip.GetProperty("objectId").GetString()!;
        Assert.Contains(await Properties(objectId), r => r.GetProperty("name").GetString() == "Placement");

        // ContextMenu (16q's ContextMenu designer starts from it): the property's own type first, written the same way.
        await Load(Window);
        (JsonElement menus, _) = await Request("property/newTypes", $$$"""{"documentId":{{{documentId}}},"componentId":"e6","name":"ContextMenu"}""");
        JsonElement menu = menus.GetProperty("types")[0];
        Assert.Equal("ContextMenu", menu.GetProperty("name").GetString());
        Assert.True(Row(await Properties("e6"), "ContextMenu").GetProperty("canCreate").GetBoolean());
        (_, JsonElement? menuError) = await Request("property/new", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"ContextMenu","typeId":{{{JsonSerializer.Serialize(menu.GetProperty("typeId").GetString())}}}}""");
        Assert.Null(menuError);
        Assert.Contains("""
                    <Border Width="50" Height="50">
                        <Border.ContextMenu>
                            <ContextMenu/>
                        </Border.ContextMenu>
                    </Border>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);

        // A type that does not fit is refused.
        (_, JsonElement? refused) = await Request("property/new", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"ContextMenu","typeId":{{{JsonSerializer.Serialize(first.GetProperty("typeId").GetString())}}}}""");
        Assert.NotNull(refused);
    }

    [Fact]
    public async Task EffectsAreNewObjectsWithTheirPropertiesAsSubRows()
    {
        await Load(Window);
        JsonElement effect = Row(await Properties("e6"), "Effect");
        Assert.Equal("Appearance", effect.GetProperty("category").GetString());
        (JsonElement types, _) = await Request("property/newTypes", $$$"""{"documentId":{{{documentId}}},"componentId":"e6","name":"Effect"}""");
        string[] names = [.. types.GetProperty("types").EnumerateArray().Select(t => t.GetProperty("name").GetString()!)];
        Assert.Contains("DropShadowEffect", names);
        Assert.Contains("BlurEffect", names);
        string shadow = types.GetProperty("types").EnumerateArray().First(t => t.GetProperty("name").GetString() == "DropShadowEffect").GetProperty("typeId").GetString()!;
        await Request("property/new", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"Effect","typeId":{{{JsonSerializer.Serialize(shadow)}}}}""");
        Assert.Contains("<Border.Effect>\n                <DropShadowEffect/>\n            </Border.Effect>", await Saved(), StringComparison.Ordinal);

        // Sub-rows: the effect's properties with their live values, set like any property.
        string objectId = Row(await Properties("e6"), "Effect").GetProperty("objectId").GetString()!;
        JsonElement depth = Row(await Properties(objectId), "ShadowDepth");
        Assert.Equal("5", depth.GetProperty("displayValue").GetString());
        Assert.Null(await Set(objectId, "ShadowDepth", "10"));
        Assert.Contains("<DropShadowEffect ShadowDepth=\"10\"/>", await Saved(), StringComparison.Ordinal);
        Assert.Equal("local", Row(await Properties(objectId), "ShadowDepth").GetProperty("valueSource").GetString());

        // An object row resets like any other, and takes references; plain text is refused.
        Assert.Null(await Set("e6", "Effect", null));
        Assert.Contains("<Border Width=\"50\" Height=\"50\"/>", await Saved(), StringComparison.Ordinal);
        Assert.Null(await Set("e6", "Style", "{x:Null}"));
        Assert.Contains("<Border Width=\"50\" Height=\"50\" Style=\"{x:Null}\"/>", await Saved(), StringComparison.Ordinal);
        Assert.NotNull(await Set("e6", "Effect", "shadow"));
    }

    [Fact]
    public async Task TheAttachedPropertiesAreListed()
    {
        await Load(Window);
        JsonElement[] list = await Properties("e5");
        Assert.Equal("Accessibility", Row(list, "AutomationProperties.Name").GetProperty("category").GetString());
        foreach (string name in new[] { "AutomationProperties.HelpText", "AutomationProperties.AutomationId", "ToolTipService.ShowDuration", "ToolTipService.InitialShowDelay",
            "ContextMenuService.Placement", "KeyboardNavigation.TabNavigation", "ScrollViewer.HorizontalScrollBarVisibility", "ScrollViewer.VerticalScrollBarVisibility" })
        {
            Assert.Contains(list, r => r.GetProperty("name").GetString() == name);
        }

        // ScrollViewer's only with a template ScrollViewer; KeyboardNavigation.IsTabStop only without an own IsTabStop.
        JsonElement[] border = await Properties("e6");
        Assert.DoesNotContain(border, r => r.GetProperty("name").GetString()!.StartsWith("ScrollViewer.", StringComparison.Ordinal));
        Assert.Contains(border, r => r.GetProperty("name").GetString() == "KeyboardNavigation.IsTabStop");
        Assert.DoesNotContain(list, r => r.GetProperty("name").GetString() == "KeyboardNavigation.IsTabStop");
        Assert.DoesNotContain(border, r => r.GetProperty("name").GetString() == "x:Uid");

        Assert.Null(await Set("e5", "AutomationProperties.Name", "Items"));
        Assert.Null(await Set("e5", "ScrollViewer.HorizontalScrollBarVisibility", "Disabled"));
        Assert.Contains("<ListBox AutomationProperties.Name=\"Items\" ScrollViewer.HorizontalScrollBarVisibility=\"Disabled\"/>", await Saved(), StringComparison.Ordinal);
        Assert.Equal("local", Row(await Properties("e5"), "AutomationProperties.Name").GetProperty("valueSource").GetString());

        // x:Uid once the document uses it.
        await Load(Window.Replace("<ListBox/>", "<ListBox x:Uid=\"List_1\"/>", StringComparison.Ordinal));
        Assert.Equal("List_1", Row(await Properties("e5"), "x:Uid").GetProperty("displayValue").GetString());
        Assert.Null(await Set("e6", "x:Uid", "Box_1"));
        Assert.Contains("<Border Width=\"50\" Height=\"50\" x:Uid=\"Box_1\"/>", await Saved(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValueSourcesTellLocalBindingResourceInheritedAndDefault()
    {
        await Load(Window.Replace("Content=\"OK\"", "Content=\"{Binding Title}\" Tag=\"OK\"", StringComparison.Ordinal));
        JsonElement[] rows = await Properties("e4");
        Assert.Equal("local", Row(rows, "Tag").GetProperty("valueSource").GetString());
        // A binding and a resource are expressions (the grid tells them apart by their text).
        Assert.Equal("expression", Row(rows, "Content").GetProperty("valueSource").GetString());
        Assert.Equal("{Binding Title}", Row(rows, "Content").GetProperty("displayValue").GetString());
        Assert.Equal("expression", Row(rows, "Background").GetProperty("valueSource").GetString());
        // {x:Null} is a value.
        Assert.Equal("local", Row(rows, "BorderBrush").GetProperty("valueSource").GetString());
        Assert.Equal("inherited", Row(rows, "FontSize").GetProperty("valueSource").GetString());
        Assert.Equal("20", Row(rows, "FontSize").GetProperty("displayValue").GetString());
        Assert.Equal("default", Row(rows, "Width").GetProperty("valueSource").GetString());
        Assert.Equal("default", Row(rows, "AutomationProperties.Name").GetProperty("valueSource").GetString());
    }

    [Fact]
    public async Task GoToSourceAndEditResourceLocateTheText()
    {
        await Load(Window);
        (JsonElement at, JsonElement? error) = await Request("property/locate", $$$"""{"documentId":{{{documentId}}},"componentId":"e4","name":"Background"}""");
        Assert.Null(error);
        Assert.Equal(file, at.GetProperty("path").GetString());
        Assert.Equal(9, at.GetProperty("line").GetInt32());
        Assert.Equal(30, at.GetProperty("column").GetInt32());
        string text = Window.ReplaceLineEndings("\n");
        Assert.Equal("Background=\"{StaticResource Accent}\"", text.Substring(at.GetProperty("start").GetInt32(), at.GetProperty("length").GetInt32()));

        (JsonElement resource, _) = await Request("property/locate", $$$"""{"documentId":{{{documentId}}},"componentId":"e4","name":"Background","resource":true}""");
        Assert.Equal(6, resource.GetProperty("line").GetInt32());
        Assert.Equal("<SolidColorBrush x:Key=\"Accent\" Color=\"Red\"/>", text.Substring(resource.GetProperty("start").GetInt32(), resource.GetProperty("length").GetInt32()));

        (_, JsonElement? unset) = await Request("property/locate", $$$"""{"documentId":{{{documentId}}},"componentId":"e4","name":"Width"}""");
        Assert.Contains("is not set in the XAML", unset!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    private string? LastSelection() =>
        notifications.LastOrDefault(n => n.Method == "selection/changed").Params is { ValueKind: JsonValueKind.Object } p
            ? string.Join(" ", p.GetProperty("componentIds").EnumerateArray().Select(e => e.GetString()))
            : null;

    [Fact]
    public async Task TheTransformEditorRefusesAResourceABindingOrAMatrixWrittenAsAnAttribute()
    {
        foreach (string written in new[] { "{StaticResource Turn}", "{Binding Angle}", "1,0,0,1,5,0" })
        {
            string text = Window.Replace("<Border Width=\"50\" Height=\"50\"/>", $"<Border Width=\"50\" Height=\"50\" RenderTransform=\"{written}\"/>", StringComparison.Ordinal);
            await Load(text);
            (_, JsonElement? error) = await Request("property/setTransform", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"RenderTransform","values":[{"name":"RotateTransform.Angle","text":"45"}]}""");
            Assert.NotNull(error);
            Assert.Contains("RenderTransform", error!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);
            (JsonElement now, _) = await Request("document/text", $$$"""{"documentId":{{{documentId}}}}""");
            Assert.Equal(text.ReplaceLineEndings("\n"), now.GetProperty("text").GetString());
        }
    }

    [Fact]
    public async Task OnlyASubRowEditKeepsTheSelectionOnItsElement()
    {
        await Load(Window.Replace("<Border Width=\"50\" Height=\"50\"/>", """
            <Border Width="50" Height="50">
                        <Border.Effect>
                            <DropShadowEffect/>
                        </Border.Effect>
                    </Border>
            """, StringComparison.Ordinal));
        // e6 Border, e7 Border.Effect, e8 DropShadowEffect: a sub-row edit keeps the Border selected.
        await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"]}""");
        Assert.Null(await Set("e8", "ShadowDepth", "3"));
        Assert.Equal("e6", LastSelection());

        // A child's property set while its parent is selected (the tab order, a smart tag) selects the child, as before.
        await Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e3"]}""");
        Assert.Null(await Set("e4", "TabIndex", "2"));
        Assert.Equal("e4", LastSelection());
    }

    [Fact]
    public async Task MultiSelectionResetResetsTheElementsThatSetIt()
    {
        await Load(Window.Replace("<ListBox/>", "<ListBox Margin=\"4\"/>", StringComparison.Ordinal));
        (JsonElement list, _) = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5","e6"]}""");
        JsonElement margin = list.GetProperty("properties").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "Margin");
        // The sources differ (local and default): the grid still knows one of them sets it.
        Assert.Equal("default", margin.GetProperty("valueSource").GetString());
        Assert.True(margin.GetProperty("isSet").GetBoolean());
        JsonElement width = list.GetProperty("properties").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "MaxWidth");
        Assert.False(width.TryGetProperty("isSet", out _));

        (_, JsonElement? error) = await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e5","e6"],"name":"Margin"}""");
        Assert.Null(error);
        string saved = await Saved();
        Assert.Contains("<ListBox/>", saved, StringComparison.Ordinal);
        Assert.Contains("<Border Width=\"50\" Height=\"50\"/>", saved, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NameRefusesABinding()
    {
        await Load(Window);
        JsonElement? error = await Set("e4", "Name", "{Binding Title}");
        Assert.Contains("is not a valid name", error!.Value.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Binding Title", await Saved(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListingSystemResourcesWritesNothing()
    {
        // The WPF namespace with a prefix: the system keys use it, and listing them changes nothing in the document.
        const string Prefixed = """
            <w:UserControl xmlns:w="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                           xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                           Width="200" Height="100">
                <w:Border Width="50" Height="50"/>
            </w:UserControl>
            """;
        await Load(Prefixed);
        (JsonElement result, JsonElement? error) = await Request("binding/resources", $$$"""{"documentId":{{{documentId}}},"componentId":"e1","propertyName":"Background","includeSystem":true}""");
        Assert.Null(error);
        JsonElement control = result.GetProperty("resources").EnumerateArray().Single(r => r.GetProperty("key").GetString() == "SystemColors.ControlBrushKey");
        Assert.Equal("{DynamicResource {x:Static w:SystemColors.ControlBrushKey}}", control.GetProperty("markup").GetString());
        (JsonElement now, _) = await Request("document/text", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(Prefixed.ReplaceLineEndings("\n"), now.GetProperty("text").GetString());
    }
}
