// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16o: Choose Items (<c>toolbox/choose</c>). The project of samples/ThirdPartyControl references
/// <c>Vendor.Gauge</c> from a package-shaped folder; choosing <c>Vendor.Gauge</c> adds it to the toolbox, and the
/// choice is kept in the designer's settings, so a new server for the same project shows it too and can drop it.
/// </summary>
public sealed class ToolboxChooseTests : IAsyncLifetime
{
    private const string Gauge = "project:Vendor.Gauge:Vendor.Gauge";
    private static readonly string Configuration = typeof(ToolboxChooseTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Release";
    private readonly string root = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private readonly string settings = Directory.CreateTempSubdirectory("designer-settings-").FullName;
    private string project = null!;
    private string view = null!;

    public async Task InitializeAsync()
    {
        // The package as NuGet lays it out (as ThirdPartyTests does): lib/<tfm> and design/.
        string samples = Path.Combine(Golden.RepoRoot, "samples", "ThirdPartyControl");
        string package = Path.Combine(root, "package");
        string lib = Directory.CreateDirectory(Path.Combine(package, "lib", "net10.0")).FullName;
        string design = Directory.CreateDirectory(Path.Combine(package, "design")).FullName;
        File.Copy(Path.Combine(samples, "Vendor.Gauge", "bin", Configuration, "net10.0", "Vendor.Gauge.dll"), Path.Combine(lib, "Vendor.Gauge.dll"));
        File.Copy(Path.Combine(samples, "Vendor.Gauge.Design", "bin", Configuration, "net10.0", "Vendor.Gauge.Design.dll"), Path.Combine(design, "Vendor.Gauge.Design.dll"));
        string consumer = Directory.CreateDirectory(Path.Combine(root, "consumer")).FullName;
        File.Copy(Path.Combine(samples, "Consumer", "Consumer.csproj"), Path.Combine(consumer, "Consumer.csproj"));
        view = Path.Combine(consumer, "View.xaml");
        await File.WriteAllTextAsync(view, """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="400" Height="300">
            </Canvas>
            """.ReplaceLineEndings("\n"));
        project = Path.Combine(consumer, "Consumer.csproj");
        await BuildAsync(project);
    }

    public Task DisposeAsync()
    {
        foreach (string dir in new[] { root, settings })
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task ChoosingAReferencedVendorControlAddsItAndSurvivesARestart()
    {
        await using (TestServer server = await TestServer.StartAsync(project, settingsDir: settings))
        {
            using Peer designer = await Peer.ConnectAsync(server);
            int documentId = await OpenAsync(designer);

            // The list: WPF NT's controls (built-ins chosen) and the referenced assembly's, not yet chosen.
            JsonElement[] offered = await ChoicesAsync(designer, documentId, "{}");
            Assert.False(Choice(offered, Gauge).GetProperty("chosen").GetBoolean());
            Assert.Equal("Vendor.Gauge", Choice(offered, Gauge).GetProperty("assemblyName").GetString());
            Assert.Contains(offered, c => c.GetProperty("id").GetString() == "project:Vendor.Gauge:Vendor.BrokenPanel");
            Assert.True(Choice(offered, "wpf:Calendar").GetProperty("chosen").GetBoolean());
            Assert.DoesNotContain(offered, c => c.GetProperty("id").GetString() is "wpf:WebBrowser" or "wpf:ContextMenu" or "wpf:Window");
            Assert.Equal(-32602, await designer.ErrorOf("toolbox/choose", $$$"""{"documentId":{{{documentId}}},"add":["project:Nope:Nope.Gizmo"]}"""));
            Assert.DoesNotContain(await ListAsync(designer, documentId), i => i.GetProperty("id").GetString() == Gauge);

            // Add the gauge, remove a built-in.
            JsonElement[] chosen = await ChoicesAsync(designer, documentId, $$$"""{"add":["{{{Gauge}}}"],"remove":["wpf:Calendar"]}""");
            Assert.True(Choice(chosen, Gauge).GetProperty("chosen").GetBoolean());
            Assert.False(Choice(chosen, "wpf:Calendar").GetProperty("chosen").GetBoolean());
            JsonElement[] items = await ListAsync(designer, documentId);
            JsonElement gauge = Assert.Single(items, i => i.GetProperty("id").GetString() == Gauge);
            Assert.Equal("Chosen items", gauge.GetProperty("category").GetString());
            Assert.Equal("Vendor.Gauge", gauge.GetProperty("typeName").GetString());
            Assert.Equal("Reference (Vendor.Gauge.dll)", gauge.GetProperty("source").GetString());
            Assert.DoesNotContain(items, i => i.GetProperty("id").GetString() == "wpf:Calendar");
        }

        Assert.True(File.Exists(Path.Combine(settings, "toolbox.json")));

        // A new server for the same project: the choice is still there, and the item drops.
        await using (TestServer server = await TestServer.StartAsync(project, settingsDir: settings))
        {
            using Peer designer = await Peer.ConnectAsync(server);
            int documentId = await OpenAsync(designer);
            JsonElement[] items = await ListAsync(designer, documentId);
            Assert.Single(items, i => i.GetProperty("id").GetString() == Gauge);
            Assert.DoesNotContain(items, i => i.GetProperty("id").GetString() == "wpf:Calendar");

            await designer.Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"{{{Gauge}}}","parentId":"e0","bounds":{"x":20,"y":30,"width":0,"height":0}}""");
            await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
            string saved = await File.ReadAllTextAsync(view);
            // The vendor's XmlnsDefinition URI with its XmlnsPrefix (Phase 16r), not clr-namespace.
            Assert.Contains("xmlns:vg=\"urn:vendor:gauge\"", saved, StringComparison.Ordinal);
            // The surface host's reader resolves the vendor's URI: the saved file loads with nothing to report.
            Assert.Equal(0, (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("diagnostics").GetArrayLength());
            // The vendor's initializer runs; the control keeps its own size, as in Visual Studio.
            Assert.Contains("""<vg:Gauge Value="50" Maximum="100" Canvas.Left="20" Canvas.Top="30"/>""", saved, StringComparison.Ordinal);

            // Taking it out again leaves the settings of this project empty.
            JsonElement[] reset = await ChoicesAsync(designer, documentId, $$$"""{"add":["wpf:Calendar"],"remove":["{{{Gauge}}}"]}""");
            Assert.False(Choice(reset, Gauge).GetProperty("chosen").GetBoolean());
            Assert.True(Choice(reset, "wpf:Calendar").GetProperty("chosen").GetBoolean());
            Assert.DoesNotContain(await ListAsync(designer, documentId), i => i.GetProperty("id").GetString() == Gauge);
        }
    }

    private static JsonElement Choice(JsonElement[] choices, string id) => Assert.Single(choices, c => c.GetProperty("id").GetString() == id);

    private async Task<int> OpenAsync(Peer designer) =>
        (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();

    private static async Task<JsonElement[]> ChoicesAsync(Peer designer, int documentId, string changes)
    {
        string parameters = changes == "{}" ? $$$"""{"documentId":{{{documentId}}}}""" : $$$"""{"documentId":{{{documentId}}},{{{changes[1..]}}}""";
        return [.. (await designer.Request("toolbox/choose", parameters)).GetProperty("controls").EnumerateArray()];
    }

    private static async Task<JsonElement[]> ListAsync(Peer designer, int documentId) =>
        [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()];

    private static async Task BuildAsync(string project)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in new[] { "build", project, "-nologo" })
        {
            info.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(info)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"dotnet build failed:\n{await output}\n{await errors}");
    }
}
