// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16h: what survives a restart of the surface host (a rebuild of the project, Reload designer, Disable project
/// code). An open editor surface is opened again under the same id, so the dialog keeps working (it gets
/// <c>editor/surfaceReset</c>); and the restarts the designer asks for itself load App.xaml's unsaved IDE buffer, as the
/// restart after a resource defined there does.
/// </summary>
public sealed class HostRestartTests : IAsyncLifetime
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
    private readonly string settings = Directory.CreateTempSubdirectory("designer-settings-").FullName;
    private string project = null!;
    private string view = null!;

    public async Task InitializeAsync()
    {
        // A copy of samples/CustomControls inside the repository, so it builds with the repository's settings.
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source, "*.cs").Concat(Directory.GetFiles(source, "*.csproj")).Concat(Directory.GetFiles(source, "*.xaml")).Concat(Directory.GetFiles(source, "*.png")))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        project = Path.Combine(projectDir, "CustomControls.csproj");
        view = Path.Combine(projectDir, "ItemsView.xaml");
        await File.WriteAllTextAsync(view, View.ReplaceLineEndings("\n"));
        await BuildAsync();
    }

    public Task DisposeAsync()
    {
        foreach (string folder in new[] { projectDir, settings })
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("rebuild")]
    [InlineData("reload")]
    [InlineData("disableProjectCode")]
    public async Task AnOpenItemsEditorStillWritesTheSourceAfterTheHostRestarts(string restart)
    {
        await using TestServer server = await TestServer.StartAsync(project, settingsDir: settings);
        using Peer designer = await Peer.ConnectAsync(server);
        // A document opened before and closed since: the new host numbers the documents it opens again differently, so
        // the editor's old host id names nothing (or another document) there.
        int closed = (await designer.Request("document/open", """{"path":"sample:basic"}""")).GetProperty("documentId").GetInt32();
        int documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
        await designer.Request("document/close", $$$"""{"documentId":{{{closed}}}}""");
        int editor = (await designer.Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Items"}""")).GetProperty("editorDocumentId").GetInt32();
        await designer.Request("viewport/set", $$$"""{"documentId":{{{editor}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":320,"height":240}""");
        int oldHost = server.Server.Hosts.HostProcessId!.Value;

        switch (restart)
        {
            case "rebuild":
                string badge = Path.Combine(projectDir, "Badge.cs");
                await File.WriteAllTextAsync(badge, (await File.ReadAllTextAsync(badge)) + "\n// rebuilt\n");
                await BuildAsync();
                break;
            case "reload":
                await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
                break;
            default:
                await designer.Request("artboard/setPreferences", """{"projectCodeDisabled":true}""");
                break;
        }

        // The client is told; the surface id is the same.
        JsonElement reset = await WithTimeout(designer.WaitFor("editor/surfaceReset", p => p.GetProperty("documentId").GetInt32() == editor), TimeSpan.FromSeconds(90));
        Assert.Equal(520, reset.GetProperty("size").GetProperty("width").GetDouble()); // with "Add another item" (Phase 16e)
        Assert.NotEqual(oldHost, server.Server.Hosts.HostProcessId!.Value);

        // Type a new item into the editor's text box, then Add: through the same surface id, into the source.
        await Pointer(designer, editor, "down", 100, 20);
        await Pointer(designer, editor, "up", 100, 20);
        foreach (char c in "Apple")
        {
            await designer.Request("input/key", $$$"""{"documentId":{{{editor}}},"kind":"down","key":"{{{c}}}","code":"","modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false}}""");
        }

        await Pointer(designer, editor, "down", 264, 20);
        await Pointer(designer, editor, "up", 264, 20);
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        Assert.Contains("<ListBoxItem Content=\"First\"/>\n        <ListBoxItem Content=\"Apple\"/>", text, StringComparison.Ordinal);
    }

    // The editor follows its element across edits: an element inserted before the ListBox moves its index, and after a
    // restart the editor still edits the ListBox. When the ListBox is deleted, the restart closes the editor.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheEditorFollowsItsElementAndIsClosedWhenItIsGone(bool delete)
    {
        await using TestServer server = await TestServer.StartAsync(project, settingsDir: settings);
        using Peer designer = await Peer.ConnectAsync(server);
        int documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
        int editor = (await designer.Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Items"}""")).GetProperty("editorDocumentId").GetInt32();
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        if (delete)
        {
            // Closed at once, on the edit itself: never rebuilt on whatever element now has its index.
            await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
            JsonElement gone = await WithTimeout(designer.WaitFor("editor/surfaceClosed", p => p.GetProperty("documentId").GetInt32() == editor), TimeSpan.FromSeconds(30));
            Assert.Contains("no longer in the document", gone.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.True(0 > await designer.ErrorOf("input/pointer", $$$"""{"documentId":{{{editor}}},"kind":"down","position":{"x":1,"y":1},"buttons":1,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":1}"""));
            await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
            Assert.False(designer.Received("editor/surfaceReset"));
            return;
        }
        else
        {
            string inserted = text.Replace("    <ListBox x:Name", "    <Button Content=\"Before\"/>\n    <ListBox x:Name", StringComparison.Ordinal);
            await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(inserted)}}}}""");
        }

        await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
        if (delete)
        {
            JsonElement closed = await WithTimeout(designer.WaitFor("editor/surfaceClosed", p => p.GetProperty("documentId").GetInt32() == editor), TimeSpan.FromSeconds(60));
            Assert.Contains("no longer in the document", closed.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.True(0 > await designer.ErrorOf("input/pointer", $$$"""{"documentId":{{{editor}}},"kind":"down","position":{"x":1,"y":1},"buttons":1,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":1}"""));
            return;
        }

        await WithTimeout(designer.WaitFor("editor/surfaceReset", p => p.GetProperty("documentId").GetInt32() == editor), TimeSpan.FromSeconds(60));
        await Pointer(designer, editor, "down", 100, 20);
        await Pointer(designer, editor, "up", 100, 20);
        foreach (char c in "Apple")
        {
            await designer.Request("input/key", $$$"""{"documentId":{{{editor}}},"kind":"down","key":"{{{c}}}","code":"","modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false}}""");
        }

        await Pointer(designer, editor, "down", 264, 20);
        await Pointer(designer, editor, "up", 264, 20);
        string after = (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        Assert.Contains("<ListBoxItem Content=\"First\"/>\n        <ListBoxItem Content=\"Apple\"/>", after, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("reload")]
    [InlineData("enableProjectCode")]
    [InlineData("rebuild")]
    public async Task HostRestartsLoadAppXamlsUnsavedBuffer(string restart)
    {
        if (restart == "enableProjectCode")
        {
            // Off first (its own restart), so turning it on again is the restart under test.
            await using TestServer first = await TestServer.StartAsync(project, settingsDir: settings);
            using Peer page = await Peer.ConnectAsync(first);
            await page.Request("artboard/setPreferences", """{"projectCodeDisabled":true}""");
        }

        await using TestServer server = await TestServer.StartAsync(project, settingsDir: settings);
        using Peer designer = await Peer.ConnectAsync(server, "vscode");
        int documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
        // The IDE has App.xaml open with a resource the disk does not have yet.
        string app = Path.Combine(projectDir, "App.xaml");
        string buffer = (await File.ReadAllTextAsync(app)).Replace("<SolidColorBrush x:Key=\"Accent\"", "<SolidColorBrush x:Key=\"Unsaved\" Color=\"Blue\"/>\n        <SolidColorBrush x:Key=\"Accent\"", StringComparison.Ordinal);
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, new Dictionary<string, string> { [app] = buffer });
        Assert.DoesNotContain("Unsaved", await Keys(designer, documentId));

        if (restart == "reload")
        {
            await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
        }
        else if (restart == "rebuild")
        {
            int oldHost = server.Server.Hosts.HostProcessId!.Value;
            string badge = Path.Combine(projectDir, "Badge.cs");
            await File.WriteAllTextAsync(badge, (await File.ReadAllTextAsync(badge)) + "\n// rebuilt\n");
            await BuildAsync();
            var clock = Stopwatch.StartNew();
            while (server.Server.Hosts.HostProcessId == oldHost || !(await Keys(designer, documentId)).Contains("Accent"))
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(90), "The surface host did not restart after the rebuild.");
                await Task.Delay(200);
            }
        }
        else
        {
            await designer.Request("artboard/setPreferences", """{"projectCodeDisabled":false}""");
        }

        Assert.Contains(app, ide.Reads);
        Assert.Contains("Unsaved", await Keys(designer, documentId));
        Assert.Contains("Accent", await Keys(designer, documentId));
    }

    [Fact]
    public async Task AnAppXamlChangedOnDiskReachesTheOpenDocuments()
    {
        // a resource another editor adds to App.xaml shows without a rebuild or the page's Reload.
        await using TestServer server = await TestServer.StartAsync(project, settingsDir: settings);
        using Peer designer = await Peer.ConnectAsync(server);
        int documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
        Assert.DoesNotContain("Saved", await Keys(designer, documentId));

        string app = Path.Combine(projectDir, "App.xaml");
        await File.WriteAllTextAsync(app, (await File.ReadAllTextAsync(app)).Replace("<SolidColorBrush x:Key=\"Accent\"", "<SolidColorBrush x:Key=\"Saved\" Color=\"Blue\"/>\n        <SolidColorBrush x:Key=\"Accent\"", StringComparison.Ordinal));
        var clock = Stopwatch.StartNew();
        while (!(await Keys(designer, documentId)).Contains("Saved"))
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), "The documents did not take App.xaml's new resource.");
            await Task.Delay(200);
        }
    }

    private static async Task<string[]> Keys(Peer designer, int documentId) =>
        [.. (await designer.Request("binding/resources", $$$"""{"documentId":{{{documentId}}},"componentId":"e1"}""")).GetProperty("resources").EnumerateArray().Select(r => r.GetProperty("key").GetString()!)];

    private static Task Pointer(Peer designer, int editor, string kind, double x, double y) =>
        designer.Request("input/pointer", $$$"""{"documentId":{{{editor}}},"kind":"{{{kind}}}","position":{"x":{{{x}}},"y":{{{y}}}},"buttons":1,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":1}""");

    private static async Task<T> WithTimeout<T>(Task<T> task, TimeSpan timeout)
    {
        Assert.Same(task, await Task.WhenAny(task, Task.Delay(timeout)));
        return await task;
    }

    private async Task BuildAsync()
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
