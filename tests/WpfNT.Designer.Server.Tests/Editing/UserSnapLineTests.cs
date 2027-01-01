// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>The user's snap lines: d:SnapLines on the root; a moved line moves or resizes the elements on it.</summary>
public sealed class UserSnapLineTests : IAsyncLifetime
{
    private const string View = """
        <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     Width="400" Height="300">
            <Canvas x:Name="panel">
                <Border x:Name="moved" Canvas.Left="100" Canvas.Top="20" Width="80" Height="30"/>
                <Border x:Name="sized" Canvas.Left="40" Canvas.Top="60" Width="60" Height="30"/>
                <Border x:Name="free" Canvas.Left="120" Canvas.Top="100" Width="50" Height="30"/>
                <Canvas x:Name="box" Canvas.Left="100" Canvas.Top="140" Width="90" Height="60">
                    <Border x:Name="inner" Canvas.Left="0" Canvas.Top="10" Width="20" Height="20"/>
                </Canvas>
            </Canvas>
        </UserControl>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-snaplines-").FullName;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
        designer = await Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    private Task<JsonElement> Request(string method, string members = "") =>
        designer.Request(method, $"{{\"documentId\":{documentId}{members}}}");

    private async Task<string> Text() => (await Request("document/text")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    // The lines as the attribute writes them.
    private async Task<string> Lines() =>
        string.Join(';', (await Request("snapLines/list")).GetProperty("lines").EnumerateArray().Select(l => (l.GetProperty("orientation").GetString() == "vertical" ? "V" : "H") + l.GetProperty("position").GetDouble()));

    private Task Set(params string[] lines) => Request("snapLines/set", $",\"lines\":[{string.Join(',', lines.Select(Line))}]");

    private Task Move(string line, double to) => Request("snapLines/move", $",\"line\":{Line(line)},\"to\":{to}");

    private static string Line(string line) => $"{{\"orientation\":\"{(line[0] == 'V' ? "vertical" : "horizontal")}\",\"position\":{line[1..]}}}";

    private async Task<JsonElement> Node(string name) =>
        (await Request("document/outline")).GetProperty("nodes").EnumerateArray().Single(n => n.TryGetProperty("name", out JsonElement v) && v.GetString() == name);

    private async Task<(double X, double Y, double Width, double Height)> Bounds(string name)
    {
        JsonElement b = (await Node(name)).GetProperty("bounds");
        return (b.GetProperty("x").GetDouble(), b.GetProperty("y").GetDouble(), b.GetProperty("width").GetDouble(), b.GetProperty("height").GetDouble());
    }

    [Fact]
    public async Task TheLinesAreKeptOnTheRootAsADesignTimeAttribute()
    {
        string before = await Text();
        Assert.Equal("", await Lines());

        await Set("H48", "V120.4", "V16", "V120");
        Assert.Equal("V16;V120;H48", await Lines());
        Assert.Contains("d:SnapLines=\"V16;V120;H48\"", await Text(), StringComparison.Ordinal);
        Assert.Contains("mc:Ignorable=\"d\"", await Text(), StringComparison.Ordinal);

        await Set();
        Assert.Equal("", await Lines());
        Assert.DoesNotContain("SnapLines", await Text(), StringComparison.Ordinal);

        // One undo step each.
        await Request("undo");
        Assert.Equal("V16;V120;H48", await Lines());
        await Request("undo");
        Assert.Equal(before, await Text());
    }

    [Fact]
    public async Task AMovedLineTakesTheElementsOnItAlongInOneStep()
    {
        await Set("V100", "V40", "H20");
        string selected = (await Node("free")).GetProperty("componentId").GetString()!;
        await Request("selection/set", $",\"componentIds\":[\"{selected}\"]");
        string before = await Text();

        await Move("V100", 115);
        Assert.Equal("V40;V115;H20", await Lines());
        Assert.Equal((115, 20, 80, 30), await Bounds("moved"));
        Assert.Equal((40, 60, 75, 30), await Bounds("sized")); // its left edge is on the line at 40
        Assert.Equal((120, 100, 50, 30), await Bounds("free"));
        Assert.Equal((115, 140, 90, 60), await Bounds("box"));
        Assert.Equal((115, 150, 20, 20), await Bounds("inner")); // along with its container, not twice

        await Request("undo");
        Assert.Equal(before, await Text());
        Assert.Equal((100, 20, 80, 30), await Bounds("moved"));

        await Move("H20", 30);
        Assert.Equal((100, 30, 80, 30), await Bounds("moved"));

        // The near edge of a resized element moves, the far one stays.
        await Move("V40", 50);
        Assert.Equal((50, 60, 50, 30), await Bounds("sized"));
    }

    [Fact]
    public async Task ALockedElementAndOneThatFillsItsContainerStay()
    {
        await Request("component/setDesignFlags", $",\"componentIds\":[\"{(await Node("moved")).GetProperty("componentId").GetString()}\"],\"isLocked\":true");
        await Set("V100", "V0");
        await Move("V100", 110);
        Assert.Equal((100, 20, 80, 30), await Bounds("moved"));
        Assert.Equal((110, 140, 90, 60), await Bounds("box"));

        await Move("V0", 10);
        Assert.Equal((0, 0, 400, 300), await Bounds("panel"));
        Assert.Equal("V10;V110", await Lines());
    }

    [Fact]
    public async Task DragsSnapToTheLines()
    {
        await Set("V200", "H150");
        string id = (await Node("free")).GetProperty("componentId").GetString()!;
        JsonElement package = await Request("drag/begin", $",\"kind\":\"move\",\"componentIds\":[\"{id}\"],\"pointer\":{{\"x\":130,\"y\":110}}");
        Assert.Equal(
            ["left 200", "right 200", "top 150", "bottom 150"],
            package.GetProperty("snapLines").EnumerateArray().Where(l => l.GetProperty("filter").GetString() == "user").Select(l => $"{l.GetProperty("type").GetString()} {l.GetProperty("offset").GetDouble()}"));
    }

    [Fact]
    public async Task AMoveOfALineThatIsNotThereIsRefused()
    {
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() => Move("V77", 80));
        Assert.Contains("no such snap line", e.Message, StringComparison.Ordinal);
    }
}
