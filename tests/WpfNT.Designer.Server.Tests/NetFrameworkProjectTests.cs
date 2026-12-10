// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// A .NET Framework 4.8 project (a copy of samples/NetFrameworkControls), built against WPF NT's net48 build and opened
/// by the designer on its own .NET: its control renders, is in the toolbox, edits save, and the project still builds.
/// </summary>
public sealed class NetFrameworkProjectTests : IAsyncLifetime
{
    // e0 StackPanel, e1 Clock, e2 Border.
    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private TestServer server = null!;
    private Editing.Peer designer = null!;
    private string view = null!;
    private string project = null!;
    private int documentId;
    private JsonElement opened;

    public async Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "NetFrameworkControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source).Where(f => !Path.GetFileName(f).StartsWith('.')))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        project = Path.Combine(projectDir, "NetFrameworkControls.csproj");
        await BuildAsync(project);
        view = Path.Combine(projectDir, "ClockView.xaml");
        server = await TestServer.StartAsync(project);
        designer = await Editing.Peer.ConnectAsync(server);
        opened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""");
        documentId = opened.GetProperty("documentId").GetInt32();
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
    public async Task TheNet48Control_Loads_IsInTheToolbox_AndEditsSave()
    {
        Assert.True(opened.GetProperty("diagnostics").GetArrayLength() == 0, opened.GetProperty("diagnostics").GetRawText());
        JsonElement listed = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        Assert.Equal("local:Clock", listed.GetProperty("title").GetString());
        Assert.True(listed.GetProperty("properties").EnumerateArray().Any(p => p.GetProperty("name").GetString() == "Caption" && p.GetProperty("displayValue").GetString() == "Office"), listed.GetRawText());

        string[] toolbox = [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray().Select(i => i.GetRawText())];
        Assert.Contains(toolbox, i => i.Contains("NetFrameworkControls.Clock", StringComparison.Ordinal));

        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Caption","text":"Lab"}""");
        await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"project:NetFrameworkControls:NetFrameworkControls.Clock","parentId":"e0","bounds":{"x":10,"y":10,"width":0,"height":0}}""");
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        string xaml = await File.ReadAllTextAsync(view);
        Assert.Contains("<local:Clock Caption=\"Lab\"/>", xaml, StringComparison.Ordinal);
        Assert.Equal(2, xaml.Split("<local:Clock").Length - 1);

        // The edited project still builds for .NET Framework.
        await BuildAsync(project);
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
