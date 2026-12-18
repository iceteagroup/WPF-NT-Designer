// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// W5: Visual Studio's collection editors beside Items and DataGrid.Columns: RowDefinitions, ColumnDefinitions, Inlines,
/// a panel's Children and Triggers. The dialog (ItemsCollectionEditor's layout): text box 8,8 200x24, Add 216,8 96x24,
/// the type list 320,8 with its first type selected.
/// </summary>
public sealed class CollectionEditorsTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <Grid x:Name="grid" Canvas.Left="20" Canvas.Top="20" Width="200" Height="100"/>
            <TextBlock x:Name="text" Canvas.Left="20" Canvas.Top="140"/>
            <StackPanel x:Name="stack" Canvas.Left="250" Canvas.Top="20"/>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-collection-editors-").FullName;
    private TestServer server = null!;
    private TestClient client = null!;
    private int documentId;
    private int nextId = 10;

    public async Task InitializeAsync()
    {
        string file = Path.Combine(dir, "View.xaml");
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

    [Theory]
    [InlineData("e1", "RowDefinitions", "<RowDefinition Height=\"Auto\"/>", "Auto")]
    [InlineData("e1", "ColumnDefinitions", "<ColumnDefinition/>", "")]
    [InlineData("e2", "Inlines", "<Run Text=\"Hello\"/>", "Hello")]
    [InlineData("e3", "Children", "<Button Content=\"OK\"", "OK")]
    [InlineData("e1", "Triggers", "<EventTrigger RoutedEvent=\"FrameworkElement.Loaded\"/>", "")]
    public async Task TheEditorIsListedAndAddsAnEntry(string component, string property, string written, string typed)
    {
        JsonElement properties = await Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{component}}}"]}""");
        Assert.Contains(properties.GetProperty("properties").EnumerateArray(), p => p.GetProperty("name").GetString() == property && p.GetProperty("hasEditor").GetBoolean());

        JsonElement opened = await Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{component}}}"],"name":"{{{property}}}"}""");
        int editor = opened.GetProperty("editorDocumentId").GetInt32();
        int width = (int)opened.GetProperty("size").GetProperty("width").GetDouble();
        int height = (int)opened.GetProperty("size").GetProperty("height").GetDouble();
        await Request("viewport/set", $$$"""{"documentId":{{{editor}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":{{{width}}},"height":{{{height}}}}""");
        if (typed.Length > 0)
        {
            await ClickAsync(editor, 100, 20);
            foreach (char c in typed)
            {
                await Request("input/key", $$$"""{"documentId":{{{editor}}},"kind":"down","key":{{{JsonSerializer.Serialize(c.ToString())}}},"code":"","modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false}}""");
            }
        }

        await ClickAsync(editor, 264, 20);
        string text = "";
        for (int i = 0; i < 100 && !text.Contains(written, StringComparison.Ordinal); i++)
        {
            await Task.Delay(100);
            text = (await Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;
        }

        Assert.Contains(written, text, StringComparison.Ordinal);
        // Content properties stay content: no <TextBlock.Inlines> or <StackPanel.Children> property element.
        Assert.DoesNotContain(".Inlines>", text, StringComparison.Ordinal);
        Assert.DoesNotContain(".Children>", text, StringComparison.Ordinal);
    }

    private async Task ClickAsync(int editor, double x, double y)
    {
        foreach (string kind in new[] { "down", "up" })
        {
            await Request("input/pointer", $$$"""{"documentId":{{{editor}}},"kind":"{{{kind}}}","position":{"x":{{{x}}},"y":{{{y}}}},"buttons":1,"modifiers":{"shift":false,"ctrl":false,"alt":false,"meta":false},"clickCount":1}""");
        }
    }

    private async Task<JsonElement> Request(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        while (true)
        {
            (System.Net.WebSockets.WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(TimeSpan.FromSeconds(60));
            if (type != System.Net.WebSockets.WebSocketMessageType.Text)
            {
                continue;
            }

            JsonElement message = JsonDocument.Parse(data).RootElement.Clone();
            if (message.TryGetProperty("id", out JsonElement got) && got.ValueKind == JsonValueKind.Number && got.GetInt32() == id)
            {
                return message.TryGetProperty("error", out JsonElement error)
                    ? throw new InvalidOperationException($"{method}: {error}")
                    : message.GetProperty("result");
            }
        }
    }
}
