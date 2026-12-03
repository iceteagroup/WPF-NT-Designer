// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Typing in the split view's XAML pane (document/update) is part of the designer's undo history in standalone mode,
/// as in Visual Studio's split view; IDE hosts own undo, so there it clears the designer's history.
/// </summary>
public sealed class SplitViewUndoTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="300" Height="200">
            <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
        </Canvas>
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-split-undo-").FullName;
    private string file = null!;
    private TestServer server = null!;

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    private async Task<(Peer Peer, int Document)> Open(string host)
    {
        Peer peer = await Peer.ConnectAsync(server, host);
        int document = (await peer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
        return (peer, document);
    }

    private static async Task<string> Text(Peer peer, int document) =>
        (await peer.Request("document/text", $$$"""{"documentId":{{{document}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    private static Task Update(Peer peer, int document, string text) =>
        peer.Request("document/update", $$$"""{"documentId":{{{document}}},"text":{{{JsonSerializer.Serialize(text)}}}}""");

    [Fact]
    public async Task TypingIsUndoneAndADesignerEditBeforeItStaysUndoable()
    {
        (Peer peer, int document) = await Open("standalone");
        using (peer)
        {
            string original = await Text(peer, document);

            // A designer edit, then typing in the pane (two updates in quick succession: one step).
            await peer.Request("property/set", $$$"""{"documentId":{{{document}}},"componentIds":["e1"],"name":"Width","text":"90"}""");
            string designed = await Text(peer, document);
            await Update(peer, document, designed.Replace("Content=\"OK\"", "Content=\"O\"", StringComparison.Ordinal));
            await Update(peer, document, designed.Replace("Content=\"OK\"", "Content=\"Ok\"", StringComparison.Ordinal));

            await peer.Request("undo", $$$"""{"documentId":{{{document}}}}""");
            Assert.Equal(designed, await Text(peer, document));
            await peer.Request("undo", $$$"""{"documentId":{{{document}}}}""");
            Assert.Equal(original, await Text(peer, document));

            // Redo brings the typing back.
            await peer.Request("redo", $$$"""{"documentId":{{{document}}}}""");
            await peer.Request("redo", $$$"""{"documentId":{{{document}}}}""");
            Assert.Contains("Content=\"Ok\"", await Text(peer, document), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task InAnIdeHostTheIdeOwnsTheHistory()
    {
        (Peer peer, int document) = await Open("vscode");
        using (peer)
        {
            await peer.Request("property/set", $$$"""{"documentId":{{{document}}},"componentIds":["e1"],"name":"Width","text":"90"}""");
            string designed = await Text(peer, document);
            string typed = designed.Replace("Content=\"OK\"", "Content=\"Ok\"", StringComparison.Ordinal);
            await Update(peer, document, typed);

            // Nothing to undo in the designer: the IDE's buffer has the history.
            await peer.Request("undo", $$$"""{"documentId":{{{document}}}}""");
            Assert.Equal(typed, await Text(peer, document));
        }
    }
}
