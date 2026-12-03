// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// Phase 16e: the Items editor's "Add another item" offers the project's own types after the container type (Visual
/// Studio's Select Object lists the project's assembly first), so a ListBox gets an item of a project data type.
/// </summary>
public sealed class ItemsEditorProjectTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <ListBox x:Name="list" Canvas.Left="20" Canvas.Top="20" Width="150" Height="120">
                <ListBoxItem Content="First"/>
            </ListBox>
        </Canvas>
        """;

    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private TestServer server = null!;
    private Editing.Peer designer = null!;
    private string view = null!;
    private int documentId;
    private int editor;

    public async Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source, "*.cs").Concat(Directory.GetFiles(source, "*.csproj")).Concat(Directory.GetFiles(source, "*.xaml")).Concat(Directory.GetFiles(source, "*.png")))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        string project = Path.Combine(projectDir, "CustomControls.csproj");
        await BuildAsync(project);
        view = Path.Combine(projectDir, "Items.xaml");
        await File.WriteAllTextAsync(view, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync(project);
        designer = await Editing.Peer.ConnectAsync(server);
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

    [Fact]
    public async Task AProjectDataTypeItemIsWrittenWithTheProjectsNamespace()
    {
        JsonElement opened = await designer.Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Items"}""");
        editor = opened.GetProperty("editorDocumentId").GetInt32();

        // The type list: ListBoxItem, then the project's types by full name (Badge, Customer, OrderLine, OrderViewModel,
        // Ribbon, UpperCaseConverter), then the toolbox.
        await Click(416, 16);
        for (int i = 0; i < 4; i++)
        {
            await Key("ArrowDown");
        }

        await Click(264, 20); // Add
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal("""
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="400" Height="300" xmlns:local="clr-namespace:CustomControls;assembly=CustomControls">
                <ListBox x:Name="list" Canvas.Left="20" Canvas.Top="20" Width="150" Height="120">
                    <ListBoxItem Content="First"/>
                    <local:OrderViewModel/>
                </ListBox>
            </Canvas>
            """.ReplaceLineEndings("\n"), (await File.ReadAllTextAsync(view)).ReplaceLineEndings("\n"));

        // One undo step takes the item and the namespace away.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(View.ReplaceLineEndings("\n"), (await File.ReadAllTextAsync(view)).ReplaceLineEndings("\n"));
    }

    private async Task Click(double x, double y)
    {
        foreach (string kind in new[] { "down", "up" })
        {
            await designer.Request("input/pointer", $$$"""{"documentId":{{{editor}}},"kind":"{{{kind}}}","position":{"x":{{{x}}},"y":{{{y}}}},"buttons":1,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":1}""");
        }
    }

    private Task Key(string key) =>
        designer.Request("input/key", $$$"""{"documentId":{{{editor}}},"kind":"down","key":{{{JsonSerializer.Serialize(key)}}},"code":"","modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false}}""");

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
