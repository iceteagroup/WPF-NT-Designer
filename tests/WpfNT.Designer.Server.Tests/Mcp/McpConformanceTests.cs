// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace WpfNT.Designer.Server.Tests.Mcp;

/// <summary>
/// The NT designers' shared MCP tool contract (docs/mcp-contract.json, the same file in the winforms-nt, wpf-nt and
/// maui-nt designers): the tool names, their annotations, the document argument, the required arguments, what the
/// server instructions mention, and the shape of the results one agent instruction relies on in every designer.
/// </summary>
public sealed class McpConformanceTests : IAsyncLifetime
{
    private const string Designer = "wpf";

    private static readonly JsonElement Contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(Golden.RepoRoot, "docs", "mcp-contract.json"))).RootElement.Clone();

    private McpFixture mcp = null!;

    public async Task InitializeAsync() => mcp = await McpFixture.StartAsync();

    public async Task DisposeAsync() => await mcp.DisposeAsync();

    private static string Prefix => Contract.GetProperty("designers").GetProperty(Designer).GetProperty("prefix").GetString()!;

    [Fact]
    public async Task TheToolsAreTheContractsTools_WithItsAnnotationsAndArguments()
    {
        string[] extras = [.. Contract.GetProperty("designers").GetProperty(Designer).GetProperty("extras").EnumerateArray().Select(e => e.GetString()!)];
        string[] core = [.. Contract.GetProperty("tools").EnumerateObject().Select(t => t.Name).Where(n => !Contract.GetProperty("designers").EnumerateObject().Any(d => d.Value.GetProperty("extras").EnumerateArray().Any(e => e.GetString() == n)))];
        IList<McpClientTool> tools = await mcp.Client.ListToolsAsync(cancellationToken: TestServer.Timeout());
        Assert.Equal([.. core.Concat(extras).Select(n => Prefix + n).Order(StringComparer.Ordinal)], tools.Select(t => t.Name).Order(StringComparer.Ordinal));

        foreach (McpClientTool tool in tools)
        {
            JsonElement rule = Contract.GetProperty("tools").GetProperty(tool.Name[Prefix.Length..]);
            Tool t = tool.ProtocolTool;
            Assert.False(string.IsNullOrWhiteSpace(t.Title ?? t.Annotations?.Title), $"{tool.Name} has no title.");
            Assert.False(string.IsNullOrWhiteSpace(t.Description), $"{tool.Name} has no description.");
            Assert.True(t.Annotations?.OpenWorldHint == false, $"{tool.Name}: openWorldHint must be false.");
            Assert.True((t.Annotations?.ReadOnlyHint ?? false) == rule.GetProperty("readOnly").GetBoolean(), $"{tool.Name}: readOnlyHint must be {rule.GetProperty("readOnly").GetBoolean()}.");

            JsonElement schema = t.InputSchema;
            JsonElement properties = schema.TryGetProperty("properties", out JsonElement p) ? p : default;
            string[] required = schema.TryGetProperty("required", out JsonElement r) ? [.. r.EnumerateArray().Select(e => e.GetString()!)] : [];
            bool hasDocument = properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty("document", out _);
            if (rule.GetProperty("document").GetString() == "optional")
            {
                Assert.True(hasDocument, $"{tool.Name} has no document argument.");
                Assert.DoesNotContain("document", required);
                Assert.Contains("integer", properties.GetProperty("document").GetRawText(), StringComparison.Ordinal);
            }
            else
            {
                Assert.False(hasDocument, $"{tool.Name} must not take a document.");
            }

            foreach (JsonElement name in rule.GetProperty("required").EnumerateArray())
            {
                Assert.True(required.Contains(name.GetString()), $"{tool.Name} must require {name.GetString()}.");
            }
        }
    }

    [Fact]
    public void TheInstructionsMentionWhatTheContractSays()
    {
        string instructions = mcp.Client.ServerInstructions ?? "";
        foreach (JsonElement word in Contract.GetProperty("instructions").GetProperty("mention").EnumerateArray())
        {
            Assert.Contains(word.GetString()!, instructions, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheResultsHaveTheContractsShape()
    {
        JsonElement context = await mcp.Call(Prefix + "get_context", new { });
        Assert.Equal(Designer, context.GetProperty("designer").GetString());
        Assert.Equal(mcp.DocumentId, context.GetProperty("document").GetProperty("document").GetInt32());
        Assert.True(context.GetProperty("document").TryGetProperty("activeAt", out _));

        JsonElement documents = await mcp.Call(Prefix + "list_documents", new { });
        JsonElement document = Assert.Single(documents.GetProperty("documents").EnumerateArray());
        Assert.Equal(mcp.DocumentId, document.GetProperty("document").GetInt32());
        Assert.True(document.GetProperty("active").GetBoolean());
        Assert.False(string.IsNullOrEmpty(document.GetProperty("path").GetString()));

        string refused = await mcp.Error(Prefix + "apply", new { operations = new object[] { new { op = "no-such-op" } } });
        Assert.Contains("Operation 1 (no-such-op)", refused, StringComparison.Ordinal);
        Assert.Contains("Nothing was changed.", refused, StringComparison.Ordinal);

        foreach (JsonElement problem in (await mcp.Call(Prefix + "check", new { })).GetProperty("problems").EnumerateArray())
        {
            Assert.All(new[] { "severity", "code", "message" }, key => Assert.Equal(JsonValueKind.String, problem.GetProperty(key).ValueKind));
        }

        CallToolResult render = await mcp.CallRaw(Prefix + "render", new { });
        Assert.Contains(render.Content, c => c is ImageContentBlock { MimeType: "image/png" });

        Assert.Contains("does not exist", await mcp.Error(Prefix + "open_document", new { path = Path.Combine(mcp.Dir, "Missing.xaml") }), StringComparison.Ordinal);
        await mcp.Call(Prefix + "set_preview", new { });
    }

    /// <summary>
    /// The tools the Rider plugin's MCP bridge lists before the designer server has run once on the machine (its
    /// resource mcp/tools.json) are the server's own: MCP_UPDATE_SNAPSHOT=1 writes them again.
    /// </summary>
    [Fact]
    public async Task TheRiderBridgesBundledToolsAreTheServersTools()
    {
        IList<McpClientTool> tools = await mcp.Client.ListToolsAsync(cancellationToken: TestServer.Timeout());
        System.Text.Json.Nodes.JsonArray list = [.. tools.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(t.ProtocolTool, ModelContextProtocol.McpJsonUtilities.DefaultOptions)))];
        string actual = new System.Text.Json.Nodes.JsonObject { ["tools"] = list }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";
        string path = Path.Combine(Golden.RepoRoot, "hosts", "rider", "src", "rider", "main", "resources", "mcp", "tools.json");
        if (Environment.GetEnvironmentVariable("MCP_UPDATE_SNAPSHOT") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
        }

        Assert.True(File.Exists(path), $"{path} is missing: run the test with MCP_UPDATE_SNAPSHOT=1.");
        Assert.True(actual == File.ReadAllText(path).ReplaceLineEndings("\n"), "The Rider bridge's bundled tools differ from the server's: run the test with MCP_UPDATE_SNAPSHOT=1.");
    }
}
