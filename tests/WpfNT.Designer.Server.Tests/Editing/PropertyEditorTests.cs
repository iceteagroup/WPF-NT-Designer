// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16d: category editors (the built-in Text and Layout blocks) and extended editors (samples/CustomControls'
/// Badge.Shape, from its design assembly in Design/) through the protocol. View: e0 StackPanel, e1 Button "ok",
/// e2 Badge "badge".
/// </summary>
public sealed class PropertyEditorTests : IClassFixture<PropertyEditorTests.Project>, IAsyncLifetime
{
    private const string TextEditor = "WpfNT.Designer.Design.TextCategoryEditor";
    private const string LayoutEditor = "WpfNT.Designer.Design.LayoutCategoryEditor";

    private const string View = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:local="clr-namespace:CustomControls;assembly=CustomControls"
                    Width="300" Height="300">
            <Button x:Name="ok" Content="OK"/>
            <local:Badge x:Name="badge" Level="2"/>
        </StackPanel>
        """;

    private readonly Project project;
    private string view = null!;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public PropertyEditorTests(Project project) => this.project = project;

    public async Task InitializeAsync()
    {
        await project.Built;
        view = Path.Combine(project.Directory, $"View{Guid.NewGuid():N}.xaml");
        await File.WriteAllTextAsync(view, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync(project.Path);
        designer = await Peer.ConnectAsync(server);
        JsonElement opened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""");
        documentId = opened.GetProperty("documentId").GetInt32();
        Assert.True(opened.GetProperty("diagnostics").GetArrayLength() == 0, opened.GetProperty("diagnostics").ToString());
    }

    public async Task DisposeAsync()
    {
        designer?.Dispose();
        if (server is not null)
        {
            await server.DisposeAsync();
        }
    }

    [Fact]
    public async Task ACategoryEditorIsListedForItsCategoryAndTakesOverItsProperties()
    {
        JsonElement list = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        JsonElement[] categories = [.. list.GetProperty("categories").EnumerateArray()];
        Assert.Contains(categories, c => c.GetProperty("name").GetString() == "Text" && c.GetProperty("editor").GetProperty("id").GetString() == TextEditor
            && c.GetProperty("editor").GetProperty("title").GetString() == "Text");
        Assert.Contains(categories, c => c.GetProperty("name").GetString() == "Layout" && c.GetProperty("editor").GetProperty("id").GetString() == LayoutEditor);

        // The editor takes over the properties of its category it consumes; the rest of the category stays its own.
        foreach (string name in new[] { "FontFamily", "FontSize", "FontWeight", "FontStyle" })
        {
            Assert.Equal(TextEditor, EditedBy(list, name));
        }

        foreach (string name in new[] { "Width", "Height", "Margin", "Padding", "HorizontalAlignment", "VerticalAlignment" })
        {
            Assert.Equal(LayoutEditor, EditedBy(list, name));
        }

        Assert.Null(EditedBy(list, "FontStretch"));
        Assert.Null(EditedBy(list, "MinWidth"));
        Assert.Null(EditedBy(list, "Content"));

        // A category editor edits one component: none for several.
        JsonElement several = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1","e2"]}""");
        Assert.False(several.TryGetProperty("categories", out _));
        Assert.Null(EditedBy(several, "Width"));

        // The Text block edits FontSize (size box 196,8 64x24) and FontWeight (Bold 8,40 32x24), one undo step each.
        string original = await Saved();
        int editor = await Open("property/openCategoryEditor", $$$"""{"documentId":{{{documentId}}},"componentId":"e1","editorId":"{{{TextEditor}}}"}""", 268, 72);
        // The grid shows both blocks: input goes to the one it is for, whichever opened last.
        int layout = await Open("property/openCategoryEditor", $$$"""{"documentId":{{{documentId}}},"componentId":"e1","editorId":"{{{LayoutEditor}}}"}""", 256, 168);
        await Click(editor, 228, 20);
        await Key(editor, "End");
        for (int i = 0; i < 6; i++)
        {
            await Key(editor, "Backspace");
        }

        await Key(editor, "2");
        await Key(editor, "0");
        await Key(editor, "Enter");
        Assert.Contains("""<Button x:Name="ok" Content="OK" FontSize="20"/>""", await Saved(), StringComparison.Ordinal);

        // The editor was rebuilt on the new document; Bold writes FontWeight.
        await Click(editor, 24, 52);
        Assert.Contains("""<Button x:Name="ok" Content="OK" FontSize="20" FontWeight="Bold"/>""", await Saved(), StringComparison.Ordinal);
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("""<Button x:Name="ok" Content="OK" FontSize="20"/>""", await Saved(), StringComparison.Ordinal);
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(original, await Saved());

        // The Layout block: an alignment button (Center, horizontal: 110,104 44x24).
        await Click(layout, 132, 116);
        Assert.Contains("""<Button x:Name="ok" Content="OK" HorizontalAlignment="Center"/>""", await Saved(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnExtendedEditorIsFlagged()
    {
        JsonElement badge = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"]}""");
        JsonElement shape = Row(badge, "Shape");
        Assert.True(shape.GetProperty("hasEditor").GetBoolean());
        Assert.True(shape.GetProperty("extendedEditor").GetBoolean());
        Assert.False(Row(badge, "Level").TryGetProperty("extendedEditor", out _));

        // Not for several components (editors edit one), as hasEditor.
        JsonElement several = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2","e2"]}""");
        Assert.False(Row(several, "Shape").TryGetProperty("extendedEditor", out _));
    }

    [Fact]
    public async Task TheVendorSamplesEditorOpensAndWritesItsValueAsOneUndoStep()
    {
        string original = await Saved();
        // The extended part: a button per shape at 8,8, 80,8 and 152,8, each 64x56.
        int editor = await Open("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Shape","extended":true}""", 224, 72);
        await Click(editor, 112, 36);
        Assert.Contains("""<local:Badge x:Name="badge" Level="2" Shape="Square"/>""", await Saved(), StringComparison.Ordinal);
        JsonElement list = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"]}""");
        Assert.Equal("Square", Row(list, "Shape").GetProperty("displayValue").GetString());

        // The rebuilt editor writes again.
        await Click(editor, 184, 36);
        Assert.Contains("""Shape="Pill"/>""", await Saved(), StringComparison.Ordinal);

        // One undo step per click.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("""Shape="Square"/>""", await Saved(), StringComparison.Ordinal);
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(original, await Saved());

        // The extended part is only for an extended editor.
        await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Level","extended":true}"""));
    }

    private static JsonElement Row(JsonElement list, string name) =>
        list.GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);

    private static string? EditedBy(JsonElement list, string name) =>
        Row(list, name).TryGetProperty("categoryEditor", out JsonElement id) ? id.GetString() : null;

    private async Task<int> Open(string method, string parameters, double width, double height)
    {
        JsonElement opened = await designer.Request(method, parameters);
        Assert.Equal(width, opened.GetProperty("size").GetProperty("width").GetDouble());
        Assert.Equal(height, opened.GetProperty("size").GetProperty("height").GetDouble());
        return opened.GetProperty("editorDocumentId").GetInt32();
    }

    private async Task Click(int editor, double x, double y)
    {
        foreach (string kind in new[] { "down", "up" })
        {
            await designer.Request("input/pointer", $$$"""{"documentId":{{{editor}}},"kind":"{{{kind}}}","position":{"x":{{{x}}},"y":{{{y}}}},"buttons":1,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":1}""");
        }
    }

    private Task Key(int editor, string key) =>
        designer.Request("input/key", $$$"""{"documentId":{{{editor}}},"kind":"down","key":{{{JsonSerializer.Serialize(key)}}},"code":"","modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false}}""");

    private async Task<string> Saved()
    {
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        return (await File.ReadAllTextAsync(view)).ReplaceLineEndings("\n");
    }

    /// <summary>A copy of samples/CustomControls with its design assembly (Design/), built once for the class.</summary>
    public sealed class Project : IDisposable
    {
        public Project()
        {
            Directory = System.IO.Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
            Path = System.IO.Path.Combine(Directory, "CustomControls.csproj");
            Built = BuildAsync();
        }

        public string Directory { get; }

        public string Path { get; }

        public Task Built { get; }

        public void Dispose()
        {
            try
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
            catch (IOException)
            {
                // A build server may still hold a file; the directory is under artifacts/.
            }
        }

        private async Task BuildAsync()
        {
            string source = System.IO.Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
            foreach (string file in System.IO.Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = System.IO.Path.GetRelativePath(source, file);
                if (relative.Split(System.IO.Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj"))
                {
                    continue;
                }

                string target = System.IO.Path.Combine(Directory, relative);
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string arg in new[] { "build", Path, "-nologo" })
            {
                info.ArgumentList.Add(arg);
            }

            using Process process = Process.Start(info)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, $"dotnet build failed:\n{await output}\n{await errors}");
            Assert.True(File.Exists(System.IO.Path.Combine(Directory, "bin", "Debug", "net10.0", "CustomControls.Design.dll")), "The design assembly was not built.");
        }
    }
}
