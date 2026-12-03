// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16g: the code-behind of a new event handler goes through the IDE host's buffer (<c>host/readFile</c>,
/// <c>host/editFile</c>) with the attribute as one step; standalone it is written on disk and linked to the undo step.
/// </summary>
public sealed class HostFileEditTests : IAsyncLifetime
{
    private const string View = """
        <UserControl x:Class="Sample.Views.MainView"
                     xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     Width="400" Height="300">
            <Grid>
                <Button x:Name="ok" Content="OK" Width="80" Height="24"/>
            </Grid>
        </UserControl>
        """;

    private const string Code = """
        using System.Windows;
        using System.Windows.Controls;

        namespace Sample.Views;

        public partial class MainView : UserControl
        {
            public MainView()
            {
                InitializeComponent();
            }
        }
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("designer-hostfiles-").FullName;
    private string file = null!;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    private string CodePath => file + ".cs";

    public async Task InitializeAsync()
    {
        file = Path.Combine(dir, "MainView.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(CodePath, Code.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync();
        designer = await Peer.ConnectAsync(server, "vscode");
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!;

    [Fact]
    public async Task AHandlerIsAddedToTheIdesUnsavedCodeBehindWithTheAttributeAsOneStep()
    {
        // The IDE's buffer has an unsaved method the disk does not.
        string buffer = Code.ReplaceLineEndings("\n").Replace("        InitializeComponent();\n    }\n", "        InitializeComponent();\n    }\n\n    private void Typed() { }\n", StringComparison.Ordinal);
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, new Dictionary<string, string> { [CodePath] = buffer });
        string view = await Text();

        JsonElement result = await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}""");
        Assert.Equal("ok_Click", result.GetProperty("handler").GetString());
        Assert.Equal(Code.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(CodePath)); // the disk is the IDE's to write

        Assert.Equal([CodePath], ide.Reads);
        JsonElement edit = Assert.Single(ide.Edits);
        Assert.Equal(CodePath, edit.GetProperty("path").GetString());
        string after = Apply(buffer, edit.GetProperty("edits"));
        Assert.Contains("    private void Typed() { }\n\n    private void ok_Click(object sender, RoutedEventArgs e)\n    {\n    }\n}", after, StringComparison.Ordinal);
        Assert.Equal(await Text(), Apply(view, edit.GetProperty("documentEdits")));
        Assert.Contains("Click=\"ok_Click\"", await Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(ide.Notifications, n => n.Method == "document/sourceChanged");
    }

    [Fact]
    public async Task ACodeBehindTheIdeDoesNotHaveOpenIsReadFromDiskAndStillEditedThroughTheIde()
    {
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}""");
        JsonElement edit = Assert.Single(ide.Edits);
        Assert.Contains("private void ok_Click", Apply(Code.ReplaceLineEndings("\n"), edit.GetProperty("edits")), StringComparison.Ordinal);
        Assert.Equal(Code.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(CodePath));
    }

    [Fact]
    public async Task ARefusalOfTheIdeFailsTheRequestAndTheStepIsNotMade()
    {
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        ide.Refuse = "the buffer changed";
        await designer.Request("selection/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e1"]}""");
        string view = await Text();
        Assert.Equal(-32600, await designer.ErrorOf("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}"""));
        Assert.Equal(view, await Text());
        Assert.Single(ide.Edits);
        // The page never saw the step, and the selection is the one before it.
        Assert.False(designer.Received("document/sourceChanged"));
        JsonElement selection = await designer.WaitFor("selection/changed", _ => true);
        while (designer.Received("selection/changed"))
        {
            selection = await designer.WaitFor("selection/changed", _ => true);
        }

        Assert.Equal(["e1"], selection.GetProperty("componentIds").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task AnErrorAnswerOfTheIdeFailsTheRequestAndTheStepIsNotMade()
    {
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, new Dictionary<string, string> { [CodePath] = Code.ReplaceLineEndings("\n") });
        string view = await Text();
        ide.ErrorFor = "host/editFile"; // as a host whose openTextDocument or linked undo throws
        Assert.Equal(-32600, await designer.ErrorOf("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}"""));
        Assert.Equal(view, await Text());
        Assert.Equal(Code.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(CodePath));

        // The designer and the IDE still agree: the next edit's base is the text the IDE has.
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Content","text":"Go"}""");
        JsonElement changed = await ide.WaitForNotification("document/sourceChanged");
        Assert.Equal(DesignerSessionHash(view), changed.GetProperty("baseHash").GetString());
    }

    [Fact]
    public async Task SourceChangedNamesTheHashOfTheTextItsEditsApplyTo()
    {
        string view = await Text();
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Content","text":"Go"}""");
        JsonElement changed = await designer.WaitFor("document/sourceChanged", _ => true);
        Assert.Equal(DesignerSessionHash(view), changed.GetProperty("baseHash").GetString());
    }

    [Fact]
    public async Task StandaloneTheStubIsWrittenOnDiskAndUndoRemovesItWithTheAttribute()
    {
        using Peer standalone = await Peer.ConnectAsync(server);
        string view = await Text();
        await standalone.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");
        await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}""");
        Assert.Contains("private void ok_Click", await File.ReadAllTextAsync(CodePath), StringComparison.Ordinal);

        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(view, await Text());
        Assert.Equal(Code.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(CodePath));
    }

    [Fact]
    public async Task AnIdeWhoseOwnUpdateOfTheDocumentIsInFlightIsStillAnsweredAndTheLateUpdateIsRebased()
    {
        // As the IDE after typing: its document/update, computed against the text before the step, is on its way (it
        // waits for the document the event/create holds) when host/readFile comes; it answers at once. The step reaches
        // the IDE's buffer with host/editFile; the update, landing after the step, must not take the step back: the
        // step is re-applied on it (Phase 16h).
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        string typed = before.Replace("Content=\"OK\"", "Content=\"Typed\"", StringComparison.Ordinal);
        Task<JsonElement>? update = null;
        ide.BeforeAnswer = () =>
        {
            update = ide.RequestAsync(99, "document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(typed)}}},"baseHash":"{{{DesignerSessionHash(before)}}}"}""");
            return Task.Delay(300);
        };
        Task<JsonElement> create = designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}""");
        Assert.Same(create, await Task.WhenAny(create, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal("ok_Click", (await create).GetProperty("handler").GetString());
        Assert.NotNull(update);
        Assert.Same(update, await Task.WhenAny(update!, Task.Delay(TimeSpan.FromSeconds(10))));
        JsonElement rebased = (await update!).GetProperty("result");
        string withStep = await Text();
        Assert.Contains("Click=\"ok_Click\"", withStep, StringComparison.Ordinal); // the step stands
        // Phase 16h: the typing does not overlap the step, so the step is re-applied on it (16g refused the
        // update as stale; it then lost the typing or the step, whichever the IDE resent).
        Assert.True(rebased.GetProperty("rebased").GetBoolean());
        Assert.Contains("Content=\"Typed\"", withStep, StringComparison.Ordinal);
        Assert.Equal(withStep, rebased.GetProperty("text").GetString());

        // A resend of the text the IDE agreed on before the step (nothing new) is still refused with the designer's text.
        JsonElement refused = (await ide.RequestAsync(103, "document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(before)}}},"baseHash":"{{{DesignerSessionHash(before)}}}"}""")).GetProperty("result");
        Assert.True(refused.GetProperty("stale").GetBoolean());
        Assert.Equal(withStep, refused.GetProperty("text").GetString());

        // Sent against the designer's text, the IDE's buffer is taken.
        string buffer = withStep.Replace("Content=\"Typed\"", "Content=\"Typed again\"", StringComparison.Ordinal);
        JsonElement taken = (await ide.RequestAsync(100, "document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(buffer)}}},"baseHash":"{{{DesignerSessionHash(withStep)}}}"}""")).GetProperty("result");
        Assert.False(taken.TryGetProperty("stale", out _));
        Assert.Equal(buffer, await Text());
    }

    [Fact]
    public async Task AnUpdateWithoutABaseIsTakenAndOneThatDidNotParseIsTheNextOnesBase()
    {
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string broken = (await Text()).Replace("</Grid>", "<Grid", StringComparison.Ordinal);
        JsonElement first = (await ide.RequestAsync(101, "document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(broken)}}}}""")).GetProperty("result");
        Assert.False(first.TryGetProperty("stale", out _));
        // The designer keeps the last text that parsed, but the IDE agreed on the broken one: it is a valid base.
        string fixedText = View.ReplaceLineEndings("\n").Replace("Content=\"OK\"", "Content=\"Fixed\"", StringComparison.Ordinal);
        JsonElement second = (await ide.RequestAsync(102, "document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(fixedText)}}},"baseHash":"{{{DesignerSessionHash(broken)}}}"}""")).GetProperty("result");
        Assert.False(second.TryGetProperty("stale", out _));
        Assert.Equal(fixedText, await Text());
    }

    [Fact]
    public async Task AnIdeWaitingForItsOwnRequestOnAnotherDocumentBeforeAnsweringIsNotStuck()
    {
        // The request gate is left while the server waits for the IDE: the IDE's own request (here on another
        // document), which it awaits before answering, goes through.
        string other = Path.Combine(dir, "Other.xaml");
        await File.WriteAllTextAsync(other, "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>");
        int otherId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(other)}}}}""")).GetProperty("documentId").GetInt32();
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        ide.BeforeAnswer = async () => await ide.RequestAsync(98, "document/outline", $$$"""{"documentId":{{{otherId}}}}""");
        Task<JsonElement> create = designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}""");
        Assert.Same(create, await Task.WhenAny(create, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal("ok_Click", (await create).GetProperty("handler").GetString());
    }

    [Fact]
    public async Task WhileTheIdeIsSlowAnotherDocumentStaysResponsiveAndASilentIdeFailsTheRequest()
    {
        await using TestServer slow = await TestServer.StartAsync(hostRequestTimeout: TimeSpan.FromSeconds(3));
        using Peer page = await Peer.ConnectAsync(slow, "vscode");
        int doc = (await page.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
        string other = Path.Combine(dir, "Other.xaml");
        await File.WriteAllTextAsync(other, "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>");
        using Peer second = await Peer.ConnectAsync(slow, "vscode");
        int otherId = (await second.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(other)}}}}""")).GetProperty("documentId").GetInt32();
        string view = (await page.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString()!;
        using FakeIde ide = await FakeIde.ConnectAsync(slow, doc, []);
        ide.Silent = true;

        var started = System.Diagnostics.Stopwatch.StartNew();
        Task<int> create = page.ErrorOf("event/create", $$$"""{"documentId":{{{doc}}},"componentId":"e2","name":"Click"}""");
        await Task.Delay(300);
        await second.Request("document/outline", $$$"""{"documentId":{{{otherId}}}}""");
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(2.5), $"the other document waited {started.Elapsed}");
        Assert.False(create.IsCompleted);

        Assert.Equal(-32600, await create);
        Assert.Equal(view, (await page.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString());
    }

    [Fact]
    public async Task ReloadAndNewOfTheDocumentWaitForTheIdeAndApplyAfterTheStep()
    {
        // Requests added by other phases (property/new of 16n, document/reload of 16p) edit or reload the document: while
        // its step waits for the IDE (HostWait), they wait too (not for the gate: a request on another document goes
        // through meanwhile), and run after it on the text with the step.
        string otherFile = Path.Combine(dir, "Other.xaml");
        await File.WriteAllTextAsync(otherFile, "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>");
        using Peer third = await Peer.ConnectAsync(server);
        int otherId = (await third.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(otherFile)}}}}""")).GetProperty("documentId").GetInt32();

        // One page each: a page reads its responses one request at a time.
        using Peer reloader = await Peer.ConnectAsync(server);
        using Peer other = await Peer.ConnectAsync(server);
        await reloader.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");
        await other.Request("document/attach", $$$"""{"documentId":{{{documentId}}}}""");
        JsonElement types = await other.Request("property/newTypes", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"ToolTip"}""");
        string typeId = types.GetProperty("types")[0].GetProperty("typeId").GetString()!;
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        Task<JsonElement>? reload = null;
        Task<JsonElement>? created = null;
        bool waited = false;
        ide.BeforeAnswer = async () =>
        {
            created = other.Request("property/new", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"ToolTip","typeId":{{{JsonSerializer.Serialize(typeId)}}}}""");
            await Task.Delay(200);
            reload = reloader.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
            await Task.Delay(200);
            await third.Request("document/outline", $$$"""{"documentId":{{{otherId}}}}""");
            waited = !reload.IsCompleted && !created.IsCompleted;
        };
        Task<JsonElement> create = designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}""");
        Assert.Same(create, await Task.WhenAny(create, Task.Delay(TimeSpan.FromSeconds(30))));
        Assert.Equal("ok_Click", (await create).GetProperty("handler").GetString());
        Assert.True(waited, "document/reload or property/new ran while the document waited for the IDE");
        Assert.NotNull(reload);
        Assert.NotNull(created);
        await reload!;
        await created!;
        string text = await Text();
        Assert.Contains("Click=\"ok_Click\"", text, StringComparison.Ordinal);
        Assert.Contains("<Button.ToolTip>", text, StringComparison.Ordinal);
        Assert.Single(ide.Edits);
    }

    // Phase 16q with 16g: a Visual Basic code-behind takes the same path as C# (the IDE's buffer, one step).
    private const string VbCode = """
        Imports System.Windows.Controls

        Partial Public Class MainView
            Inherits UserControl

            Public Sub New()
                InitializeComponent()
            End Sub
        End Class
        """;

    private async Task<(string Path, int Document)> OpenVisualBasicAsync()
    {
        string vbDir = Directory.CreateDirectory(Path.Combine(dir, "vb")).FullName;
        string vb = Path.Combine(vbDir, "MainView.xaml");
        await File.WriteAllTextAsync(vb, View.ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(vb + ".vb", VbCode.ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(Path.Combine(vbDir, "Sample.vbproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><RootNamespace>Sample.Views</RootNamespace></PropertyGroup>
              <ItemGroup><Import Include="System.Windows" /></ItemGroup>
            </Project>
            """);
        int doc = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(vb)}}}}""")).GetProperty("documentId").GetInt32();
        return (vb + ".vb", doc);
    }

    [Fact]
    public async Task AVisualBasicHandlerGoesIntoTheIdesBufferWithTheAttributeAsOneStep()
    {
        (string vbPath, int doc) = await OpenVisualBasicAsync();
        string buffer = VbCode.ReplaceLineEndings("\n").Replace("    End Sub\n", "    End Sub\n\n    Private Sub Typed()\n    End Sub\n", StringComparison.Ordinal);
        using FakeIde ide = await FakeIde.ConnectAsync(server, doc, new Dictionary<string, string> { [vbPath] = buffer });
        string view = (await designer.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString()!;

        JsonElement result = await designer.Request("event/create", $$$"""{"documentId":{{{doc}}},"componentId":"e2","name":"Click"}""");
        Assert.Equal("ok_Click", result.GetProperty("handler").GetString());
        Assert.Equal(vbPath, result.GetProperty("codePath").GetString());
        Assert.Equal(VbCode.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(vbPath)); // the disk is the IDE's to write

        Assert.Equal([vbPath], ide.Reads);
        JsonElement edit = Assert.Single(ide.Edits);
        Assert.Equal(vbPath, edit.GetProperty("path").GetString());
        string after = Apply(buffer, edit.GetProperty("edits"));
        Assert.Contains("    Private Sub Typed()\n    End Sub\n\n    Private Sub ok_Click(sender As Object, e As RoutedEventArgs)\n\n    End Sub\nEnd Class", after, StringComparison.Ordinal);
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString()!;
        Assert.Equal(text, Apply(view, edit.GetProperty("documentEdits")));
        Assert.Contains("Click=\"ok_Click\"", text, StringComparison.Ordinal);

        // View Code reads the IDE's buffer too: the line is the one the IDE shows.
        JsonElement located = await designer.Request("code/locate", $$$"""{"documentId":{{{doc}}},"handler":"Typed","includeText":true}""");
        Assert.Equal(10, located.GetProperty("line").GetInt32());
        Assert.Equal(buffer, located.GetProperty("text").GetString());
    }

    [Fact]
    public async Task StandaloneAVisualBasicStubIsWrittenOnDiskAndUndoRemovesItWithTheAttribute()
    {
        (string vbPath, int doc) = await OpenVisualBasicAsync();
        using Peer standalone = await Peer.ConnectAsync(server);
        await standalone.Request("document/attach", $$$"""{"documentId":{{{doc}}}}""");
        string view = (await designer.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString()!;
        await designer.Request("event/create", $$$"""{"documentId":{{{doc}}},"componentId":"e2","name":"Click"}""");
        Assert.Contains("Private Sub ok_Click(sender As Object, e As RoutedEventArgs)", await File.ReadAllTextAsync(vbPath), StringComparison.Ordinal);

        await designer.Request("undo", $$$"""{"documentId":{{{doc}}}}""");
        Assert.Equal(view, (await designer.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString());
        Assert.Equal(VbCode.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(vbPath));
    }

    [Fact]
    public async Task ACancellationInsideARequestIsAnErrorAndTheConnectionGoesOn()
    {
        await using TestServer faulty = await TestServer.StartAsync(dispatchHook: method => method == "document/outline" ? throw new OperationCanceledException() : Task.CompletedTask);
        using Peer page = await Peer.ConnectAsync(faulty);
        int doc = (await page.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
        Assert.Equal(-32603, await page.ErrorOf("document/outline", $$$"""{"documentId":{{{doc}}}}"""));
        Assert.Contains("<Button", (await page.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    private static string DesignerSessionHash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    private static string Apply(string text, JsonElement edits)
    {
        foreach (JsonElement e in edits.EnumerateArray())
        {
            int start = e.GetProperty("start").GetInt32();
            text = text[..start] + e.GetProperty("newText").GetString() + text[(start + e.GetProperty("length").GetInt32())..];
        }

        return text;
    }
}
