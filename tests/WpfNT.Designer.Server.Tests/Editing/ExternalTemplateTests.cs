// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 15h: a template defined in App.xaml or a merged resource dictionary. Edit Current points to that file, and
/// that file's designer edits the template on a preview control, as Visual Studio does.
/// </summary>
public sealed class ExternalTemplateTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="600" Height="400">
            <Button x:Name="ok" Canvas.Left="10" Canvas.Top="10" Width="100" Height="30" Content="OK" Template="{StaticResource AppRound}"/>
            <Button x:Name="pill" Canvas.Left="10" Canvas.Top="60" Width="100" Height="30" Content="Pill" Style="{StaticResource Pill}"/>
        </Canvas>
        """;

    private const string App = """
        <Application xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Application.Resources>
                <ResourceDictionary>
                    <ResourceDictionary.MergedDictionaries>
                        <ResourceDictionary Source="Shapes.xaml"/>
                    </ResourceDictionary.MergedDictionaries>
                    <ControlTemplate x:Key="AppRound" TargetType="{x:Type Button}">
                        <Border x:Name="chrome" Background="LightBlue" BorderBrush="Navy" BorderThickness="1" CornerRadius="4">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                    </ControlTemplate>
                </ResourceDictionary>
            </Application.Resources>
        </Application>
        """;

    private const string Shapes = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Style x:Key="Pill" TargetType="{x:Type Button}">
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="{x:Type Button}">
                            <Grid x:Name="pillRoot" Background="Orange">
                                <ContentPresenter Margin="6,2"/>
                            </Grid>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
        </ResourceDictionary>
        """;

    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    private string AppPath => Path.Combine(projectDir, "App.xaml");

    private string ShapesPath => Path.Combine(projectDir, "Shapes.xaml");

    public async Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source, "*.cs").Concat(Directory.GetFiles(source, "*.csproj")).Concat(Directory.GetFiles(source, "*.xaml")).Concat(Directory.GetFiles(source, "*.png")))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        await File.WriteAllTextAsync(AppPath, App.ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(ShapesPath, Shapes.ReplaceLineEndings("\n"));
        string project = Path.Combine(projectDir, "CustomControls.csproj");
        await BuildAsync(project);
        string view = Path.Combine(projectDir, "Orders.xaml");
        await File.WriteAllTextAsync(view, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync(project);
        designer = await Peer.ConnectAsync(server);
        documentId = await Open(view);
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

    private async Task<int> Open(string path) =>
        (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(path)}}}}""")).GetProperty("documentId").GetInt32();

    private async Task<JsonElement[]> Outline(int document) =>
        [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{document}}}}""")).GetProperty("nodes").EnumerateArray()];

    private async Task<string> Id(int document, string name) =>
        (await Outline(document)).Single(n => Prop(n, "name") == name).GetProperty("componentId").GetString()!;

    private static string? Prop(JsonElement node, string name) =>
        node.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private async Task<string> Text(int document) =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{document}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    [Fact]
    public async Task EditCurrentPointsToTheFileThatHoldsTheTemplate()
    {
        JsonElement result = await designer.Request("view/templateScope", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id(documentId, "ok")}}}"}""");
        Assert.Equal(Path.GetFullPath(AppPath), Path.GetFullPath(Prop(result, "path")!), ignoreCase: true);
        Assert.Equal("AppRound", Prop(result, "templateKey"));
        Assert.DoesNotContain(await Outline(documentId), n => Prop(n, "templateOf") is not null);

        result = await designer.Request("view/templateScope", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await Id(documentId, "pill")}}}"}""");
        Assert.Equal(Path.GetFullPath(ShapesPath), Path.GetFullPath(Prop(result, "path")!), ignoreCase: true);
        Assert.Equal("Pill", Prop(result, "templateKey"));
    }

    [Fact]
    public async Task AppXamlsTemplateIsEditedOnAPreview()
    {
        int app = await Open(AppPath);
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{app}}},"templateKey":"AppRound"}""");
        JsonElement[] nodes = await Outline(app);
        JsonElement template = nodes.Single(n => Prop(n, "typeName") == "ControlTemplate");
        string templateId = Prop(template, "componentId")!;
        JsonElement[] parts = [.. nodes.Where(n => Prop(n, "templateOf") == templateId)];
        Assert.Equal(["Border", "ContentPresenter"], parts.Select(n => Prop(n, "typeName")));
        Assert.True(parts[0].GetProperty("bounds").GetProperty("width").GetDouble() >= 80);

        // An edit is a minimal edit of App.xaml's text, in App.xaml's own history; the scope stays.
        await designer.Request("property/set", $$$"""{"documentId":{{{app}}},"componentIds":["{{{Prop(parts[0], "componentId")}}}"],"name":"CornerRadius","text":"9"}""");
        Assert.Contains("""<Border x:Name="chrome" Background="LightBlue" BorderBrush="Navy" BorderThickness="1" CornerRadius="9">""", await Text(app), StringComparison.Ordinal);
        Assert.Contains(await Outline(app), n => Prop(n, "name") == "chrome" && Prop(n, "templateOf") is not null);
        await designer.Request("undo", $$$"""{"documentId":{{{app}}}}""");
        Assert.Equal(App.ReplaceLineEndings("\n"), await Text(app));

        // Return scope shows the dictionary as before.
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{app}}}}""");
        Assert.DoesNotContain(await Outline(app), n => Prop(n, "templateOf") is not null);
    }

    [Fact]
    public async Task AStylesTemplateInADictionaryIsEditedOnAPreview()
    {
        int shapes = await Open(ShapesPath);
        await designer.Request("view/templateScope", $$$"""{"documentId":{{{shapes}}},"templateKey":"Pill"}""");
        JsonElement[] nodes = await Outline(shapes);
        string templateId = Prop(nodes.Single(n => Prop(n, "typeName") == "ControlTemplate"), "componentId")!;
        Assert.Equal(["Grid", "ContentPresenter"], nodes.Where(n => Prop(n, "templateOf") == templateId).Select(n => Prop(n, "typeName")));
        Assert.Equal("pillRoot", Prop(nodes.First(n => Prop(n, "templateOf") == templateId), "name"));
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
