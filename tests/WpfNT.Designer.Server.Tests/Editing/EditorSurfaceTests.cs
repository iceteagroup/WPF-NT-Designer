// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 7 done-when "a collection editor works": the built-in Items editor is a streamed surface that takes the
/// client's pointer and keyboard input; its buttons change the document, one undo step each.
/// </summary>
public sealed class EditorSurfaceTests : IAsyncLifetime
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

    private readonly string dir = Directory.CreateTempSubdirectory("designer-editor-").FullName;
    private readonly List<(string Method, JsonElement Params)> notifications = [];
    private string file = null!;
    private TestServer server = null!;
    private TestClient client = null!;
    private int documentId;
    private int editor;
    private int nextId = 10;

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
        client = await server.ConnectAsync();
        await client.InitializeAsync();
        documentId = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    private async Task<JsonElement> Request(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        while (true)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(TimeSpan.FromSeconds(60));
            if (type != WebSocketMessageType.Text)
            {
                continue;
            }

            JsonElement message = JsonDocument.Parse(data).RootElement.Clone();
            if (message.TryGetProperty("method", out JsonElement m))
            {
                notifications.Add((m.GetString()!, message.GetProperty("params")));
                continue;
            }

            if (message.GetProperty("id").GetInt32() == id)
            {
                return message.TryGetProperty("error", out JsonElement error)
                    ? throw new InvalidOperationException($"{method}: {error}")
                    : message.GetProperty("result");
            }
        }
    }

    private async Task Pointer(string kind, double x, double y) =>
        await Request("input/pointer", $$$"""{"documentId":{{{editor}}},"kind":"{{{kind}}}","position":{"x":{{{x}}},"y":{{{y}}}},"buttons":1,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":1}""");

    private Task Key(string key) =>
        Request("input/key", $$$"""{"documentId":{{{editor}}},"kind":"down","key":{{{JsonSerializer.Serialize(key)}}},"code":"","modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false}}""");

    private async Task<string> Saved()
    {
        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        return (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n");
    }

    [Fact]
    public async Task TheItemsEditorAddsRemovesAndUndoes()
    {
        JsonElement properties = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        JsonElement items = properties.GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Items");
        Assert.True(items.GetProperty("hasEditor").GetBoolean());
        Assert.True(items.GetProperty("isReadOnly").GetBoolean());

        JsonElement opened = await Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Items"}""");
        editor = opened.GetProperty("editorDocumentId").GetInt32();
        Assert.Equal(520, opened.GetProperty("size").GetProperty("width").GetDouble()); // with "Add another item" (Phase 16e)

        // Type a new item into the text box, then Add.
        await Pointer("down", 100, 20);
        await Pointer("up", 100, 20);
        foreach (char c in "Apple")
        {
            await Key(c.ToString());
        }

        await Pointer("down", 264, 20);
        await Pointer("up", 264, 20);
        Assert.Contains(notifications, n => n.Method == "document/sourceChanged" && n.Params.GetProperty("documentId").GetInt32() == documentId);
        Assert.Contains("""
                    <ListBoxItem Content="First"/>
                    <ListBoxItem Content="Apple"/>
                </ListBox>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);

        // The editor was rebuilt on the new document: select "First" (the list's first row) and remove it.
        await Pointer("down", 60, 50);
        await Pointer("up", 60, 50);
        await Pointer("down", 264, 52);
        await Pointer("up", 264, 52);
        string removed = await Saved();
        Assert.DoesNotContain("First", removed, StringComparison.Ordinal);
        Assert.Contains("<ListBoxItem Content=\"Apple\"/>", removed, StringComparison.Ordinal);

        // One undo step per button.
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("<ListBoxItem Content=\"First\"/>", await Saved(), StringComparison.Ordinal);

        // Pointer input to the design surface itself is refused (the client handles it).
        await Assert.ThrowsAsync<InvalidOperationException>(() => Request("input/pointer", $$$"""{"documentId":{{{documentId}}},"kind":"move","position":{"x":1,"y":1},"buttons":0,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":0}"""));
    }
}
