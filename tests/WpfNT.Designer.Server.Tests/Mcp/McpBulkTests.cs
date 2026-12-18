// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Mcp;

/// <summary>
/// The bulk writes and the feedback: wpf_apply (operations as one undo step, with $refs), wpf_write_source (the XAML
/// itself, rebased on the user's changes) and wpf_check (diagnostics and the layout lint).
/// </summary>
public sealed class McpBulkTests : IAsyncLifetime
{
    private McpFixture mcp = null!;

    public async Task InitializeAsync() => mcp = await McpFixture.StartAsync();

    public async Task DisposeAsync() => await mcp.DisposeAsync();

    [Fact]
    public async Task ApplyBuildsALayoutAsOneStep_WithRefs_AndAllOrNothing()
    {
        string before = await mcp.Source();
        JsonElement applied = await mcp.Call("wpf_apply", new
        {
            operations = new object[]
            {
                new { op = "add", type = "StackPanel", parent = "dock", @ref = "buttons" },
                new { op = "add", type = "Button", parent = "$buttons", @ref = "save", values = new Dictionary<string, object> { ["Content"] = "Save" } },
                new { op = "add", type = "Button", parent = "$buttons", values = new Dictionary<string, object> { ["x:Name"] = "cancel", ["Content"] = "Cancel" } },
                new { op = "set", element = "$save", values = new Dictionary<string, object> { ["Width"] = "80" } },
            },
        });
        JsonElement[] results = [.. applied.GetProperty("results").EnumerateArray()];
        Assert.Equal(["add", "add", "add", "set"], results.Select(r => r.GetProperty("op").GetString()));
        Assert.Equal("save", applied.GetProperty("refs").GetProperty("save").GetString());
        string source = await mcp.Source();
        Assert.Contains("<StackPanel x:Name=\"buttons\"", source, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"save\"", source, StringComparison.Ordinal);
        Assert.Contains("Width=\"80\"", source, StringComparison.Ordinal);
        Assert.Contains("Content=\"Cancel\"", source, StringComparison.Ordinal);
        Assert.True(applied.TryGetProperty("problems", out _));

        // One undo takes all of it back.
        await mcp.Call("wpf_invoke_command", new { command = "undo" });
        Assert.Equal(before, await mcp.Source());

        // A refused operation (the third) changes nothing, and the error names it.
        string error = await mcp.Error("wpf_apply", new
        {
            operations = new object[]
            {
                new { op = "add", type = "Button", parent = "stack", @ref = "a" },
                new { op = "set", element = "$a", values = new Dictionary<string, object> { ["Content"] = "A" } },
                new { op = "set", element = "$a", values = new Dictionary<string, object> { ["NoSuchProperty"] = "1" } },
            },
        });
        Assert.Contains("Operation 3 (set)", error, StringComparison.Ordinal);
        Assert.Contains("Nothing was changed.", error, StringComparison.Ordinal);
        Assert.Equal(before, await mcp.Source());
        Assert.Contains("No earlier add has ref", await mcp.Error("wpf_apply", new { operations = new object[] { new { op = "set", element = "$x", values = new { Content = "A" } } } }), StringComparison.Ordinal);
        Assert.Contains("cannot be part of an apply", await mcp.Error("wpf_apply", new { operations = new object[] { new { op = "command", command = "undo" } } }), StringComparison.Ordinal);
        Assert.Equal(before, await mcp.Source());
    }

    [Fact]
    public async Task WriteSourceTakesEditsOrTheWholeText_AndReportsWhatDoesNotLoad()
    {
        // The whole text only after a read.
        Assert.Contains("wpf_get_source", await mcp.Error("wpf_write_source", new { text = "<UserControl/>" }), StringComparison.Ordinal);

        // Edits of quoted text.
        JsonElement written = await mcp.Call("wpf_write_source", new { edits = new[] { new { oldText = "Content=\"OK\"", newText = "Content=\"Done\"" } } });
        Assert.True(written.GetProperty("written").GetBoolean());
        Assert.Contains("<Button x:Name=\"ok\" Content=\"Done\"/>", await mcp.Source(), StringComparison.Ordinal);
        Assert.Contains("not in", await mcp.Error("wpf_write_source", new { edits = new[] { new { oldText = "Content=\"Nope\"", newText = "x" } } }), StringComparison.Ordinal);

        // A user's change since the read is rebased, not lost.
        string read = McpFixture.Text(await mcp.CallRaw("wpf_get_source", new { }));
        await mcp.Designer.Request("property/setMany", $$$"""{"documentId":{{{mcp.DocumentId}}},"componentIds":["e0"],"values":[{"name":"Width","text":"420"}]}""");
        JsonElement replaced = await mcp.Call("wpf_write_source", new { text = read.Replace("Text=\"Order\"", "Text=\"New order\"", StringComparison.Ordinal) });
        string source = await mcp.Source();
        Assert.Contains("Text=\"New order\"", source, StringComparison.Ordinal);
        Assert.Contains("Width=\"420\"", source, StringComparison.Ordinal);
        Assert.True(replaced.GetProperty("rebased").GetBoolean());

        // XAML that does not load: the problems say so.
        JsonElement broken = await mcp.Call("wpf_write_source", new { edits = new[] { new { oldText = "<Button x:Name=\"ok\"", newText = "<Buton x:Name=\"ok\"" } } });
        JsonElement[] problems = [.. broken.GetProperty("problems").EnumerateArray()];
        Assert.Contains(problems, p => p.GetProperty("code").GetString() == "element-load" && p.GetProperty("message").GetString()!.Contains("Buton", StringComparison.Ordinal));

        // XAML that does not parse: the error and its line.
        JsonElement unparsed = await mcp.Call("wpf_write_source", new { edits = new[] { new { oldText = "<Buton x:Name=\"ok\"", newText = "<Button x:Name=\"ok\" <" } } });
        Assert.Contains(unparsed.GetProperty("problems").EnumerateArray(), p => p.GetProperty("code").GetString() == "xaml-syntax" && p.GetProperty("severity").GetString() == "error");
    }

    [Fact]
    public async Task AWriteThatLeavesXamlThatDoesNotParseIsUndoneAndRedone()
    {
        // WPF-2: undo after a write of XAML that does not parse brings the text back, and redo the broken text again.
        string before = await mcp.Source();
        await mcp.Call("wpf_write_source", new { edits = new[] { new { oldText = "<Button x:Name=\"ok\"", newText = "<Button x:Name=\"ok\" <" } } });
        string broken = await mcp.Source();
        Assert.NotEqual(before, broken);

        await mcp.Call("wpf_invoke_command", new { command = "undo" });
        Assert.Equal(before, await mcp.Source());
        await mcp.Call("wpf_invoke_command", new { command = "redo" });
        Assert.Equal(broken, await mcp.Source());
        await mcp.Call("wpf_invoke_command", new { command = "undo" });
        Assert.Equal(before, await mcp.Source());
    }

    [Fact]
    public async Task CheckFindsOverlapsAndElementsOutsideTheirParent()
    {
        Assert.DoesNotContain((await mcp.Call("wpf_check", new { })).GetProperty("problems").EnumerateArray(), p => p.GetProperty("code").GetString() is "overlap" or "outside-parent");
        JsonElement applied = await mcp.Call("wpf_apply", new
        {
            operations = new object[]
            {
                new { op = "add", type = "Border", parent = "board", placement = new { left = 12, top = 12, width = 40, height = 20 }, @ref = "over" },
                new { op = "add", type = "Border", parent = "board", placement = new { left = 5000, top = 10, width = 40, height = 20 }, @ref = "lost" },
            },
        });
        JsonElement[] problems = [.. applied.GetProperty("problems").EnumerateArray()];
        Assert.Contains(problems, p => p.GetProperty("code").GetString() == "overlap");
        Assert.Contains(problems, p => p.GetProperty("code").GetString() is "outside-parent" && p.GetProperty("element").GetString() == "lost");
        Assert.Equal(problems.Length, (await mcp.Call("wpf_check", new { })).GetProperty("problems").GetArrayLength());
    }
}
