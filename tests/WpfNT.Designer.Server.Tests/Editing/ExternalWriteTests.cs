// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// WPF-1: in standalone mode the file is the document's only source. Another program's write is taken while the
/// designer has no unsaved changes; with unsaved changes the next save is refused once instead of overwriting it.
/// </summary>
public sealed class ExternalWriteTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Content="OK"/>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-external-write-").FullName;
    private string file = null!;
    private TestServer server = null!;
    private TestClient client = null!;
    private int documentId;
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

    [Fact]
    public async Task AWriteByAnotherProgramIsTakenWhileTheDesignerHasNoChanges()
    {
        string changed = View.ReplaceLineEndings("\n").Replace("Content=\"OK\"", "Content=\"Changed\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(file, changed);
        string text = "";
        for (int i = 0; i < 100 && text != changed; i++)
        {
            await Task.Delay(100);
            text = await TextAsync();
        }

        Assert.Equal(changed, text);

        // A designer save now writes the taken text, nothing older.
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Width","text":"90"}""");
        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        string saved = await File.ReadAllTextAsync(file);
        Assert.Contains("Content=\"Changed\"", saved, StringComparison.Ordinal);
        Assert.Contains("Width=\"90\"", saved, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnderUnsavedChangesASaveIsRefusedOnceThenOverwrites()
    {
        await Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"],"name":"Width","text":"90"}""");
        string other = View.ReplaceLineEndings("\n").Replace("Content=\"OK\"", "Content=\"Other\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(file, other);
        await Task.Delay(600);

        // The designer keeps its unsaved change; the other program's text is not taken over it.
        Assert.Contains("Width=\"90\"", await TextAsync(), StringComparison.Ordinal);
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Request("document/save", $$$"""{"documentId":{{{documentId}}}}"""));
        Assert.Contains("changed on disk", refused.Message, StringComparison.Ordinal);
        Assert.Equal(other, await File.ReadAllTextAsync(file));

        await Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("Width=\"90\"", await File.ReadAllTextAsync(file), StringComparison.Ordinal);
    }

    private async Task<string> TextAsync() =>
        (await Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;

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
            if (message.TryGetProperty("id", out JsonElement got) && got.ValueKind == JsonValueKind.Number && got.GetInt32() == id)
            {
                return message.TryGetProperty("error", out JsonElement error)
                    ? throw new InvalidOperationException($"{method}: {error}")
                    : message.GetProperty("result");
            }
        }
    }
}
