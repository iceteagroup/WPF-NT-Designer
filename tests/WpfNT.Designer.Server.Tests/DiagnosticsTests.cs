// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;
using WpfNT.Designer.Server.Tests.Editing;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// Phase 9f: what the designer reports when a document cannot be shown, in full or in part: a code per kind of problem,
/// the element and the XAML location, the exception and the line of the user's code that threw, why the project's
/// controls are missing, and whether the surface still shows the last text that loaded.
/// </summary>
public sealed class DiagnosticsTests : IAsyncLifetime
{
    // The line of the throw statement in Thrower.cs below (1-based).
    private const int ThrowLine = 10;

    private const string Thrower = """
        // A control whose constructor throws, to test the designer's error report.
        namespace CustomControls;

        /// <summary>Fails on purpose.</summary>
        public class Thrower : System.Windows.Controls.Control
        {
            /// <summary>Throws.</summary>
            public Thrower()
            {
                throw new System.InvalidOperationException("Thrower fails on purpose.");
            }
        }

        """;

    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", "diag-" + Guid.NewGuid().ToString("N"));
    private string project = null!;

    public Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source, "*.cs").Concat(Directory.GetFiles(source, "*.csproj")).Concat(Directory.GetFiles(source, "*.xaml")).Concat(Directory.GetFiles(source, "*.png")))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        File.WriteAllText(Path.Combine(projectDir, "Thrower.cs"), Thrower);
        project = Path.Combine(projectDir, "CustomControls.csproj");
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        try
        {
            Directory.Delete(projectDir, recursive: true);
        }
        catch (IOException)
        {
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task ASyntaxErrorIsADocumentErrorWithItsLocation()
    {
        string file = Write("Broken.xaml", "<UserControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"300\" Height=\"200\">\n  <Grid>\n    <Button Content=\"OK\"\n  </Grid>\n</UserControl>\n");
        await using TestServer server = await TestServer.StartAsync();
        using Peer designer = await Peer.ConnectAsync(server);
        JsonElement diagnostic = Single(await Open(designer, file));
        Assert.Equal("xaml-syntax", diagnostic.GetProperty("code").GetString());
        Assert.Equal("error", diagnostic.GetProperty("severity").GetString());
        Assert.Equal(file, diagnostic.GetProperty("path").GetString());
        Assert.Equal(4, diagnostic.GetProperty("line").GetInt32());
        Assert.False(diagnostic.TryGetProperty("exception", out _));
    }

    [Fact]
    public async Task AnUnknownElementIsShownAsAPlaceholderAndNamed()
    {
        string file = Write("Unknown.xaml", "<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"300\" Height=\"200\">\n  <Button Content=\"OK\"/>\n  <FancyGauge Value=\"3\"/>\n</StackPanel>\n");
        await using TestServer server = await TestServer.StartAsync();
        using Peer designer = await Peer.ConnectAsync(server);
        JsonElement diagnostic = Single(await Open(designer, file));
        Assert.Equal("element-load", diagnostic.GetProperty("code").GetString());
        Assert.Equal("warning", diagnostic.GetProperty("severity").GetString());
        Assert.Equal("e2", diagnostic.GetProperty("componentId").GetString());
        Assert.Equal(3, diagnostic.GetProperty("line").GetInt32());
        Assert.Contains("FancyGauge", diagnostic.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AControlWhoseCodeThrowsNamesTheExceptionAndTheLineOfUserCode()
    {
        await BuildAsync();
        string file = Write("ThrowerView.xaml", "<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:c=\"clr-namespace:CustomControls;assembly=CustomControls\" Width=\"300\" Height=\"200\">\n  <Button Content=\"OK\"/>\n  <c:Thrower/>\n</StackPanel>\n");
        await using TestServer server = await TestServer.StartAsync(project);
        using Peer designer = await Peer.ConnectAsync(server);
        JsonElement diagnostic = Single(await Open(designer, file));
        Assert.Equal("element-load", diagnostic.GetProperty("code").GetString());
        Assert.Equal("e2", diagnostic.GetProperty("componentId").GetString());
        Assert.Equal(3, diagnostic.GetProperty("line").GetInt32());

        // The message is what the code threw, not XAML's "the constructor threw an exception".
        Assert.Equal("c:Thrower could not be loaded: Thrower fails on purpose.", diagnostic.GetProperty("message").GetString());
        JsonElement exception = diagnostic.GetProperty("exception");
        Assert.Equal("System.InvalidOperationException", exception.GetProperty("type").GetString());
        Assert.Equal("Thrower fails on purpose.", exception.GetProperty("message").GetString());
        JsonElement[] frames = [.. exception.GetProperty("frames").EnumerateArray()];
        JsonElement user = frames.First(f => f.GetProperty("user").GetBoolean());
        Assert.Equal("CustomControls.Thrower..ctor", user.GetProperty("method").GetString());
        Assert.Equal(Path.Combine(projectDir, "Thrower.cs"), user.GetProperty("path").GetString());
        Assert.Equal(ThrowLine, user.GetProperty("line").GetInt32());
        // The framework's own frames are there too, marked as not the user's.
        Assert.Contains(frames, f => !f.GetProperty("user").GetBoolean());
    }

    [Fact]
    public async Task AProjectThatWasNotBuiltSaysSo()
    {
        string file = Write("Plain.xaml", "<Canvas xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"300\" Height=\"200\"/>\n");
        await using TestServer server = await TestServer.StartAsync(project);
        using Peer designer = await Peer.ConnectAsync(server);
        JsonElement diagnostic = Single(await Open(designer, file));
        Assert.Equal("project-load", diagnostic.GetProperty("code").GetString());
        Assert.Equal("warning", diagnostic.GetProperty("severity").GetString());
        Assert.Equal(project, diagnostic.GetProperty("path").GetString());
        Assert.Contains("has not been built", diagnostic.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    // a project that cannot be read (here a target that fails while the design-time build reads it) is
    // reported on the page, with the build's message.
    [Fact]
    public async Task AProjectThatCannotBeReadSaysSo()
    {
        string broken = Path.Combine(projectDir, "Broken.csproj");
        File.WriteAllText(broken, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><Target Name=\"Broken\" BeforeTargets=\"ResolveAssemblyReferences;CoreCompile;Build\"><Error Text=\"Broken on purpose.\"/></Target><Import Project=\"Missing.targets\"/></Project>");
        string file = Write("Plain2.xaml", "<Canvas xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"300\" Height=\"200\"/>\n");
        await using TestServer server = await TestServer.StartAsync(broken);
        using Peer designer = await Peer.ConnectAsync(server);
        JsonElement diagnostic = Single(await Open(designer, file));
        Assert.Equal("project-load", diagnostic.GetProperty("code").GetString());
        Assert.Equal("warning", diagnostic.GetProperty("severity").GetString());
        Assert.Contains("could not be read", diagnostic.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TextThatDoesNotParseLeavesTheSurfaceStaleUntilItIsFixed()
    {
        const string Good = "<Canvas xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"300\" Height=\"200\">\n  <Button Content=\"OK\"/>\n</Canvas>\n";
        string file = Write("Typed.xaml", Good);
        await using TestServer server = await TestServer.StartAsync();
        using Peer designer = await Peer.ConnectAsync(server);
        int id = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();

        await designer.Request("document/update", $$$"""{"documentId":{{{id}}},"text":{{{JsonSerializer.Serialize(Good.Replace("<Button Content=\"OK\"/>", "<Button Content=\"OK\"", StringComparison.Ordinal))}}}}""");
        JsonElement stale = await designer.WaitFor("diagnostics/update", p => p.GetProperty("documentId").GetInt32() == id);
        Assert.True(stale.GetProperty("stale").GetBoolean());
        JsonElement diagnostic = Single(stale.GetProperty("diagnostics"));
        Assert.Equal("xaml-syntax", diagnostic.GetProperty("code").GetString());
        Assert.Equal(3, diagnostic.GetProperty("line").GetInt32());

        await designer.Request("document/update", $$$"""{"documentId":{{{id}}},"text":{{{JsonSerializer.Serialize(Good.Replace("OK", "Fixed", StringComparison.Ordinal))}}}}""");
        JsonElement fixedUpdate = await designer.WaitFor("diagnostics/update", p => p.GetProperty("documentId").GetInt32() == id);
        Assert.False(fixedUpdate.TryGetProperty("stale", out _));
        Assert.Equal(0, fixedUpdate.GetProperty("diagnostics").GetArrayLength());
    }

    [Fact]
    public async Task AnElementThatStopsLoadingIsReportedAndClearedWhenFixed()
    {
        const string Good = "<Canvas xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"300\" Height=\"200\">\n  <Button Content=\"OK\"/>\n</Canvas>\n";
        string file = Write("Edited.xaml", Good);
        await using TestServer server = await TestServer.StartAsync();
        using Peer designer = await Peer.ConnectAsync(server);
        int id = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();

        // Well-formed text whose element cannot be created: a placeholder, not a stale surface.
        await designer.Request("document/update", $$$"""{"documentId":{{{id}}},"text":{{{JsonSerializer.Serialize(Good.Replace("<Button", "<Buton", StringComparison.Ordinal))}}}}""");
        JsonElement broken = await designer.WaitFor("diagnostics/update", p => p.GetProperty("documentId").GetInt32() == id);
        Assert.False(broken.TryGetProperty("stale", out _));
        JsonElement diagnostic = Single(broken.GetProperty("diagnostics"));
        Assert.Equal("element-load", diagnostic.GetProperty("code").GetString());
        Assert.Equal("e1", diagnostic.GetProperty("componentId").GetString());

        await designer.Request("document/update", $$$"""{"documentId":{{{id}}},"text":{{{JsonSerializer.Serialize(Good)}}}}""");
        JsonElement cleared = await designer.WaitFor("diagnostics/update", p => p.GetProperty("documentId").GetInt32() == id);
        Assert.Equal(0, cleared.GetProperty("diagnostics").GetArrayLength());
    }

    private static JsonElement Single(JsonElement diagnostics)
    {
        Assert.Equal(1, diagnostics.GetArrayLength());
        return diagnostics[0];
    }

    private static async Task<JsonElement> Open(Peer designer, string file) =>
        (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("diagnostics");

    private string Write(string name, string text)
    {
        string path = Path.Combine(projectDir, name);
        File.WriteAllText(path, text);
        return path;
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
