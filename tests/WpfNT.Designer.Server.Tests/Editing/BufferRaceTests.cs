// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using WpfNT.Designer.Server.Editing;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16h: when the IDE's buffer changed while a designer edit was on its way, the server re-applies the
/// edit on the buffer (its span shifted through the typing) instead of dropping it, and drops it with a warning only
/// when the spans overlap. Both for a <c>document/update</c> computed before the edit, and for a <c>host/editFile</c>
/// refused because the document's buffer moved on.
/// </summary>
public sealed class BufferRaceTests : IAsyncLifetime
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

    private readonly string dir = Directory.CreateTempSubdirectory("designer-race-").FullName;
    private string file = null!;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;
    private int nextId = 200;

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

    private async Task<JsonElement> Update(FakeIde ide, string text, string baseText) =>
        (await ide.RequestAsync(nextId++, "document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(text)}}},"baseHash":"{{{Hash(baseText)}}}"}""")).GetProperty("result");

    [Fact]
    public async Task APropertyEditAndABufferInsertEarlierInTheFileBothEndUpInTheText()
    {
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        // The designer's property edit goes out (to the IDE as document/sourceChanged against `before`)...
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Width","text":"120"}""");
        Assert.Contains("Width=\"120\"", await Text(), StringComparison.Ordinal);
        // ...while the user typed earlier in the file: the IDE's update, computed against `before`, arrives first.
        string typed = before.Replace("    <Grid>", "    <Grid Margin=\"4\">", StringComparison.Ordinal);
        JsonElement result = await Update(ide, typed, before);

        string both = typed.Replace("Width=\"80\"", "Width=\"120\"", StringComparison.Ordinal);
        Assert.True(result.GetProperty("rebased").GetBoolean());
        Assert.Equal(both, result.GetProperty("text").GetString());
        Assert.Equal(both, await Text());
        // The page gets the typing (the designer's edit it has already).
        JsonElement changed = await designer.WaitFor("document/sourceChanged", p => p.GetProperty("edits")[0].GetProperty("newText").GetString()!.Contains("Margin", StringComparison.Ordinal));
        Assert.Equal(Hash(before.Replace("Width=\"80\"", "Width=\"120\"", StringComparison.Ordinal)), changed.GetProperty("baseHash").GetString());

        // The same update again (a retransmission) is not rebased twice: the answer is the designer's text, both kept.
        JsonElement repeated = await Update(ide, typed, before);
        Assert.True(repeated.GetProperty("rebased").GetBoolean());
        Assert.Equal(both, repeated.GetProperty("text").GetString());
        Assert.Equal(both, await Text());

        // The IDE moves on again before applying the answer: sent against the text it sent, it is rebased again.
        string more = typed.Replace("Height=\"24\"", "Height=\"30\"", StringComparison.Ordinal);
        JsonElement again = await Update(ide, more, typed);
        Assert.True(again.GetProperty("rebased").GetBoolean());
        Assert.Equal(more.Replace("Width=\"80\"", "Width=\"120\"", StringComparison.Ordinal), await Text());
    }

    [Fact]
    public async Task DesignerStepsOnEitherSideOfTheTypingAreRebasedOneByOne()
    {
        // Two designer edits far apart (the root's Width, the Button's Height) and typing between them (the Grid): as one
        // span the designer's changes would cover the typing; step by step neither does.
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e0"],"name":"Width","text":"420"}""");
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Height","text":"30"}""");
        string typed = before.Replace("    <Grid>", "    <Grid Margin=\"4\">", StringComparison.Ordinal);
        JsonElement result = await Update(ide, typed, before);
        Assert.True(result.GetProperty("rebased").GetBoolean());
        string expected = typed.Replace("Width=\"400\"", "Width=\"420\"", StringComparison.Ordinal).Replace("Height=\"24\"", "Height=\"30\"", StringComparison.Ordinal);
        Assert.Equal(expected, await Text());
    }

    [Fact]
    public async Task TypingDeletedAndRetypedIsNotTakenForARetransmission()
    {
        // The IDE's typing B is taken, then deleted (back at A); a designer step goes out while the same B is typed
        // again: the update (A, B) is new, not the earlier one again, so it is rebased and the retyped text kept.
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string a = await Text();
        string b = a.Replace("    <Grid>", "    <Grid Margin=\"4\">", StringComparison.Ordinal);
        Assert.False((await Update(ide, b, a)).TryGetProperty("stale", out _));
        Assert.False((await Update(ide, a, b)).TryGetProperty("stale", out _));
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Width","text":"120"}""");
        JsonElement result = await Update(ide, b, a);
        string both = b.Replace("Width=\"80\"", "Width=\"120\"", StringComparison.Ordinal);
        Assert.True(result.GetProperty("rebased").GetBoolean());
        Assert.Equal(both, result.GetProperty("text").GetString());
        Assert.Equal(both, await Text());
    }

    [Fact]
    public void UndoingAStepMergedIntoAnEarlierOneAfterARebaseKeepsTheTyping()
    {
        // Typing in quick succession is one undo step: a step re-applied on a moved buffer that merged into the
        // entry before it goes back to that entry's text with the typing on it.
        const string Start = """<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Tag="a" Width="1" Height="1"/>""";
        string first = Start.Replace("Width=\"1\"", "Width=\"2\"", StringComparison.Ordinal);
        string second = first.Replace("Height=\"1\"", "Height=\"2\"", StringComparison.Ordinal);
        var editor = new DocumentEditor(file, WpfNT.Designer.Serialization.Xaml.XamlDocument.Parse(Start));
        Assert.NotNull(editor.ReplaceText(first, keepHistory: true));
        EditResult merged = editor.ReplaceText(second, keepHistory: true)!;
        string Typed(string text) => text.Replace("Tag=\"a\"", "Tag=\"typed\"", StringComparison.Ordinal);
        editor.RebaseStep(merged, Typed(second), Typed(first), null);
        Assert.Equal(Typed(second), editor.Model.Text);
        editor.Undo();
        Assert.Equal(Typed(Start), editor.Model.Text);
    }

    [Fact]
    public async Task TypingUndoneBackToAnEarlierTextIsRebasedToo()
    {
        // The IDE's typing is taken, a designer edit goes out, and the user undoes the typing: the buffer is a text the
        // designer had before, but not the update's base, so it is new and the edit is re-applied on it.
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        string typed = before.Replace("    <Grid>", "    <Grid Margin=\"4\">", StringComparison.Ordinal);
        Assert.False((await Update(ide, typed, before)).TryGetProperty("stale", out _));
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Width","text":"120"}""");
        JsonElement result = await Update(ide, before, typed);
        Assert.True(result.GetProperty("rebased").GetBoolean());
        Assert.Equal(before.Replace("Width=\"80\"", "Width=\"120\"", StringComparison.Ordinal), await Text());
    }

    [Fact]
    public async Task OverlappingSpansDropTheEditWithAWarningInTheProblemsStrip()
    {
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Content","text":"Go"}""");
        string typed = before.Replace("Content=\"OK\"", "Content=\"Typed\"", StringComparison.Ordinal);
        JsonElement result = await Update(ide, typed, before);

        Assert.True(result.GetProperty("dropped").GetBoolean());
        Assert.False(result.TryGetProperty("rebased", out _));
        Assert.Equal(typed, await Text());
        JsonElement diagnostics = await designer.WaitFor("diagnostics/update", p => p.GetProperty("diagnostics").EnumerateArray().Any(d => d.TryGetProperty("code", out JsonElement c) && c.GetString() == "edit-conflict"));
        JsonElement warning = diagnostics.GetProperty("diagnostics").EnumerateArray().Single(d => d.GetProperty("code").GetString() == "edit-conflict");
        Assert.Equal("Your edit conflicted with typing and was not applied.", warning.GetProperty("message").GetString());
        Assert.Equal("warning", warning.GetProperty("severity").GetString());
    }

    [Fact]
    public async Task AnUpdateThatBringsNothingNewIsRefusedWithTheDesignersText()
    {
        // The IDE's resend of the text it agreed on, computed before a designer step reached it (Phase 16g): rebasing it
        // would only repeat the step; it is refused with the designer's text, as before.
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Width","text":"120"}""");
        string withStep = await Text();
        JsonElement result = await Update(ide, before, before);
        Assert.True(result.GetProperty("stale").GetBoolean());
        Assert.Equal(withStep, result.GetProperty("text").GetString());
        Assert.Equal(withStep, await Text());

        // A base the designer never had is refused the same way.
        JsonElement unknown = await Update(ide, before + " ", "nothing the designer had");
        Assert.True(unknown.GetProperty("stale").GetBoolean());
    }

    [Fact]
    public async Task AnUpdateThatDoesNotParseIsRebasedAndRemembered()
    {
        // Typing mid-way (a tag not closed yet) while a designer edit is on its way: the edit is re-applied on the
        // broken text; the surface keeps the last text that parsed and reports the error, and the rebased text is the
        // document's text (what the pane shows) and the IDE's base from then on.
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Width","text":"120"}""");
        string withStep = await Text();
        string broken = before.Replace("    <Grid>", "    <Grid><Border", StringComparison.Ordinal);
        JsonElement result = await Update(ide, broken, before);
        string rebased = broken.Replace("Width=\"80\"", "Width=\"120\"", StringComparison.Ordinal);
        Assert.True(result.GetProperty("rebased").GetBoolean());
        Assert.Equal(rebased, result.GetProperty("text").GetString());
        Assert.Contains("Width=\"120\"", withStep, StringComparison.Ordinal);
        Assert.Equal(rebased, await Text());
        JsonElement toPage = await designer.WaitFor("document/sourceChanged", p => p.GetProperty("baseHash").GetString() == Hash(withStep));
        Assert.Equal(rebased, Apply(withStep, toPage.GetProperty("edits")));
        await designer.WaitFor("diagnostics/update", p => p.GetProperty("diagnostics").EnumerateArray().Any(d => d.TryGetProperty("code", out JsonElement c) && c.GetString() == "xaml-syntax"));

        string fixedText = rebased.Replace("<Grid><Border", "<Grid>", StringComparison.Ordinal);
        JsonElement next = await Update(ide, fixedText, rebased);
        Assert.False(next.TryGetProperty("stale", out _));
        Assert.Equal(fixedText, await Text());
    }

    [Fact]
    public async Task AStepWhoseDocumentBufferMovedIsReappliedOnItAndAskedAgain()
    {
        // host/editFile refused because the user typed in the XAML (earlier in the file): the IDE gives its buffer with
        // the refusal; the step's edit is re-applied on it and asked again, against that buffer.
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        string typed = before.Replace("    <Grid>", "    <Grid Margin=\"4\">", StringComparison.Ordinal);
        ide.EditFileAnswer = p => p.GetProperty("documentBaseHash").GetString() == Hash(typed)
            ? null
            : JsonSerializer.Serialize(new { applied = false, message = "MainView.xaml changed in the editor meanwhile; try again.", documentText = typed });

        JsonElement created = await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}""");
        Assert.Equal("ok_Click", created.GetProperty("handler").GetString());
        Assert.Equal(2, ide.Edits.Count);
        JsonElement retry = ide.Edits[1];
        string text = await Text();
        Assert.Contains("Margin=\"4\"", text, StringComparison.Ordinal);
        Assert.Contains("Click=\"ok_Click\"", text, StringComparison.Ordinal);
        Assert.Equal(text, Apply(typed, retry.GetProperty("documentEdits")));
        // The IDE has the step (with host/editFile): no sourceChanged for it; the page gets it all.
        Assert.DoesNotContain(ide.Notifications, n => n.Method == "document/sourceChanged");
        JsonElement changed = await designer.WaitFor("document/sourceChanged", _ => true);
        Assert.Equal(text, Apply(before, changed.GetProperty("edits")));

        // A late update against the text before the typing gets both the typing and the step, one at a time (the
        // history has the typing and the step on it, not one change that the update's own change would overlap).
        string other = before.Replace("Height=\"300\"", "Height=\"310\"", StringComparison.Ordinal);
        JsonElement late = await Update(ide, other, before);
        Assert.True(late.GetProperty("rebased").GetBoolean());
        Assert.Equal(text.Replace("Height=\"300\"", "Height=\"310\"", StringComparison.Ordinal), await Text());
    }

    [Fact]
    public async Task UndoingAStepReappliedOnAMovedBufferKeepsTheTyping()
    {
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        string typed = before.Replace("    <Grid>", "    <Grid Margin=\"4\">", StringComparison.Ordinal);
        ide.EditFileAnswer = p => p.GetProperty("documentBaseHash").GetString() == Hash(typed)
            ? null
            : JsonSerializer.Serialize(new { applied = false, message = "changed", documentText = typed });
        await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}""");
        Assert.Contains("Click=\"ok_Click\"", await Text(), StringComparison.Ordinal);

        // Undoing the step takes back the step only: the typing stays.
        ide.EditFileAnswer = null;
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(typed, await Text());
    }

    [Fact]
    public async Task AStepThatOverlapsTheTypingIsNotMadeAndTheBufferIsTaken()
    {
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        // Typed on the Button's tag, where the Click attribute goes.
        string typed = before.Replace("Height=\"24\"/>", "Height=\"24\" IsDefault=\"True\"/>", StringComparison.Ordinal);
        ide.EditFileAnswer = _ => JsonSerializer.Serialize(new { applied = false, message = "changed", documentText = typed });

        Assert.Equal(-32600, await designer.ErrorOf("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}"""));
        Assert.Single(ide.Edits);
        Assert.Equal(typed, await Text());
        await designer.WaitFor("diagnostics/update", p => p.GetProperty("diagnostics").EnumerateArray().Any(d => d.TryGetProperty("code", out JsonElement c) && c.GetString() == "edit-conflict"));
        // The IDE agreed on its buffer when it refused: it gets no sourceChanged for it; its next update is based on it.
        Assert.DoesNotContain(ide.Notifications, n => n.Method == "document/sourceChanged");
        JsonElement next = await Update(ide, typed + "\n", typed);
        Assert.False(next.TryGetProperty("stale", out _));
    }

    [Fact]
    public async Task TypingThatDoesNotParseReachesTheIdeBuffersAndIsNeverOverwritten()
    {
        // typing in the page's split view that does not parse is the document's text, as in Visual Studio's XAML
        // view: it goes to every IDE buffer (which becomes dirty), the pane reads it back, a designer edit made on the
        // last text that loaded is refused instead of overwriting it, and a revert in the IDE goes back to everyone.
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        using FakeIde other = await FakeIde.ConnectAsync(server, documentId, []);
        string kept = await Text();
        Assert.False((await Update(ide, kept, kept)).TryGetProperty("stale", out _));
        Assert.False(designer.Received("document/sourceChanged"));

        string typed = kept.Replace("<Button", "<Button <", StringComparison.Ordinal);
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(typed)}}}}""");
        await designer.WaitFor("diagnostics/update", p => p.GetProperty("diagnostics").EnumerateArray().Any(d => d.TryGetProperty("code", out JsonElement c) && c.GetString() == "xaml-syntax"));
        foreach (FakeIde host in (FakeIde[])[ide, other])
        {
            JsonElement typing = await host.WaitForNotification("document/sourceChanged");
            Assert.Equal(Hash(kept), typing.GetProperty("baseHash").GetString());
            Assert.Equal(typed, Apply(kept, typing.GetProperty("edits")));
        }

        // The pane reads the typed text back; the surface keeps the last text that loaded and refuses edits.
        Assert.Equal(typed, await Text());
        Assert.Equal(-32600, await designer.ErrorOf("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Width","text":"120"}"""));
        Assert.Equal(typed, await Text());
        Assert.Single(ide.Notifications, n => n.Method == "document/sourceChanged");

        // The IDE's File: Revert to the text that loaded (its agreed text is the typed one): the page and the other IDE
        // host get the change back; the IDE that sent it does not.
        JsonElement result = await Update(ide, kept, typed);
        Assert.False(result.TryGetProperty("stale", out _));
        JsonElement changed = await designer.WaitFor("document/sourceChanged", p => p.GetProperty("baseHash").GetString() == Hash(typed));
        Assert.Equal(kept, Apply(typed, changed.GetProperty("edits")));
        await designer.WaitFor("diagnostics/update", p => !p.GetProperty("diagnostics").EnumerateArray().Any(d => d.TryGetProperty("code", out JsonElement c) && c.GetString() == "xaml-syntax"));
        Assert.Equal(kept, await Text());
        Assert.Single(ide.Notifications, n => n.Method == "document/sourceChanged");
        Assert.Equal(2, other.Notifications.Count(n => n.Method == "document/sourceChanged"));

        // Editing works again.
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Width","text":"120"}""");
        Assert.Contains("Width=\"120\"", await Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FixingTheTypingInThePaneSendsTheIdeTheChangeFromItsText()
    {
        // once the pane's text parses again, the step goes to the IDE from the unparsed text it has.
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string kept = await Text();
        string typed = kept.Replace("<Button", "<Button <", StringComparison.Ordinal);
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(typed)}}}}""");
        await ide.WaitForNotification("document/sourceChanged");
        string fixedText = kept.Replace("<Button", "<Button Tag=\"x\"", StringComparison.Ordinal);
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(fixedText)}}}}""");
        Assert.Equal(fixedText, await Text());
        for (int i = 0; i < 50 && ide.Notifications.Count(n => n.Method == "document/sourceChanged") < 2; i++)
        {
            await Task.Delay(20);
        }

        JsonElement change = ide.Notifications.Where(n => n.Method == "document/sourceChanged").ElementAt(1).Params;
        Assert.Equal(Hash(typed), change.GetProperty("baseHash").GetString());
        Assert.Equal(fixedText, Apply(typed, change.GetProperty("edits")));
    }

    [Fact]
    public async Task AStepReappliedOnABufferThatDoesNotParseGoesToThePageWithThatBuffer()
    {
        // the IDE takes the step re-applied on typing that does not parse yet; the page gets that text too (not
        // the step on the text before the typing), and it is the document's text, though the surface keeps the step's.
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string before = await Text();
        string typed = before.Replace("    <Grid>", "    <Grid <", StringComparison.Ordinal);
        ide.EditFileAnswer = p => p.GetProperty("documentBaseHash").GetString() == Hash(typed)
            ? null
            : JsonSerializer.Serialize(new { applied = false, message = "changed", documentText = typed });

        await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e2","name":"Click"}""");
        string retried = Apply(typed, ide.Edits[1].GetProperty("documentEdits"));
        Assert.Contains("<Grid <", retried, StringComparison.Ordinal);
        Assert.Contains("Click=\"ok_Click\"", retried, StringComparison.Ordinal);
        Assert.Equal(retried, await Text());
        JsonElement changed = await designer.WaitFor("document/sourceChanged", _ => true);
        Assert.Equal(Hash(before), changed.GetProperty("baseHash").GetString());
        Assert.Equal(retried, Apply(before, changed.GetProperty("edits")));
        Assert.DoesNotContain(ide.Notifications, n => n.Method == "document/sourceChanged");
    }

    [Fact]
    public async Task TypingAfterSavingTextThatDoesNotParseMakesTheDocumentDirtyAgain()
    {
        // the saved text that does not parse is the clean text; typing on from it is a change again, and going
        // back to it is clean.
        string kept = await Text();
        string typed = kept.Replace("<Button", "<Button <", StringComparison.Ordinal);
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(typed)}}}}""");
        await designer.WaitFor("document/dirtyChanged", p => p.GetProperty("isDirty").GetBoolean());
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        await designer.WaitFor("document/dirtyChanged", p => !p.GetProperty("isDirty").GetBoolean());
        Assert.Equal(typed, (await File.ReadAllTextAsync(file)).TrimStart('\uFEFF'));

        string more = typed.Replace("<Button <", "<Button <<", StringComparison.Ordinal);
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(more)}}}}""");
        await designer.WaitFor("document/dirtyChanged", p => p.GetProperty("isDirty").GetBoolean());
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(typed)}}}}""");
        await designer.WaitFor("document/dirtyChanged", p => !p.GetProperty("isDirty").GetBoolean());

        // The text that loaded is not the saved one any more: going back to it is a change.
        await designer.Request("document/update", $$$"""{"documentId":{{{documentId}}},"text":{{{JsonSerializer.Serialize(kept)}}}}""");
        await designer.WaitFor("document/dirtyChanged", p => p.GetProperty("isDirty").GetBoolean());
    }

    [Fact]
    public async Task AHostRefreshOfTheAgreedTextAfterADesignerEditIsRefusedAndTheEditStays()
    {
        // after a revert to the agreed text the host sends that text against itself; a designer edit reached the
        // server first. The refresh is refused as stale with the designer's text, which keeps the edit, and the IDE gets
        // the edit on the agreed text (the host applies it rather than sending its buffer again).
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, []);
        string kept = await Text();
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"],"name":"Width","text":"120"}""");
        string edited = await Text();
        Assert.Contains("Width=\"120\"", edited, StringComparison.Ordinal);

        JsonElement refresh = await Update(ide, kept, kept);
        Assert.True(refresh.GetProperty("stale").GetBoolean());
        Assert.Equal(edited, refresh.GetProperty("text").GetString());
        Assert.Equal(edited, await Text());
        JsonElement changed = await ide.WaitForNotification("document/sourceChanged");
        Assert.Equal(Hash(kept), changed.GetProperty("baseHash").GetString());
        Assert.Equal(edited, Apply(kept, changed.GetProperty("edits")));
    }

    [Theory]
    [InlineData("abcdef", "XYabcdef", "abcdeZ", "XYabcdeZ")] // typed before the edit: shifted
    [InlineData("abcdef", "abcdefXY", "Zbcdef", "ZbcdefXY")] // typed after the edit
    [InlineData("abcdef", "aXYdef", "abZdef", null)] // overlap
    [InlineData("abcdef", "abXcdef", "abYcdef", null)] // two insertions at one place
    [InlineData("abcdef", "abcXdef", "abZdef", null)] // touching
    [InlineData("abcdef", "abcdef", "abZdef", "abZdef")] // nothing typed
    [InlineData("<B/><B/>", "<B x/><B/>", "<B/><B/><B/>", null)] // an element inserted next to identical ones could be anywhere among them
    [InlineData("<P/><A/><B/><B/>", "<P x/><A/><B/><B/>", "<P/><A/><B/><B/><B/>", "<P x/><A/><B/><B/><B/>")] // typing outside that range
    [InlineData("<A/>\n  <B/>\n", "<A/> \n  <B/>\n", "<A/>\n  <B/>\n  <B/>\n", null)] // a partial slide: the line could start inside <A/>
    public void TheRebaseShiftsTheEditPastTheTypingAndRefusesOverlaps(string baseText, string theirs, string ours, string? expected) =>
        Assert.Equal(expected, TextRebase.Rebase(baseText, theirs, ours));

    private static string Hash(string text) =>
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
