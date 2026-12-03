// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// a Visual Basic project (a copy of samples/VbApp, a .vbproj) built and opened as an IDE opens it. Its VB control
/// renders, its x:Class leaves the root namespace out, and the events tab shows the handlers its code-behind wires by
/// the XAML or by a Handles clause; a handler wired by Handles is opened, never wired a second time by the XAML.
/// </summary>
public sealed class VisualBasicProjectTests : IAsyncLifetime
{
    // e0 Window, e1 StackPanel, e2 StatusBadge, e3 TextBox, e4 StackPanel, e5 okButton, e6 cancelButton.
    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private TestServer server = null!;
    private Editing.Peer designer = null!;
    private string view = null!;
    private string code = null!;
    private int documentId;
    private JsonElement opened;

    public async Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "VbApp");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source).Where(f => !Path.GetFileName(f).StartsWith('.')))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        string project = Path.Combine(projectDir, "VbApp.vbproj");
        await BuildAsync(project);
        view = Path.Combine(projectDir, "MainWindow.xaml");
        code = view + ".vb";
        server = await TestServer.StartAsync(project);
        designer = await Editing.Peer.ConnectAsync(server);
        opened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""");
        documentId = opened.GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        try
        {
            Directory.Delete(projectDir, recursive: true);
        }
        catch (IOException)
        {
            // A build server may still hold a file; the directory is under artifacts/.
        }
    }

    [Fact]
    public async Task TheVbWindow_LoadsWithItsVbControl()
    {
        Assert.Equal(0, opened.GetProperty("diagnostics").GetArrayLength());
        // The window's own grid (a Window root is drawn as a frame: its object-valued rows once failed the grid).
        JsonElement window = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e0"]}""");
        Assert.Contains(window.GetProperty("properties").EnumerateArray(), p => p.GetProperty("name").GetString() == "Title" && p.GetProperty("displayValue").GetString() == "VB App");
        JsonElement listed = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["e2"]}""");
        Assert.Equal("status (local:StatusBadge)", listed.GetProperty("title").GetString());
        Assert.True(listed.GetProperty("properties").EnumerateArray().Any(p => p.GetProperty("name").GetString() == "Text" && p.GetProperty("displayValue").GetString() == "Signed out"), listed.GetRawText());

        // The project's VB control is in the toolbox; the window's own class (VbApp.MainWindow, x:Class="MainWindow") is not.
        string[] toolbox = [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray().Select(i => i.GetRawText())];
        Assert.Contains(toolbox, i => i.Contains("StatusBadge", StringComparison.Ordinal));
        Assert.DoesNotContain(toolbox, i => i.Contains("MainWindow", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheEventsTab_ShowsHandlersWiredByTheXaml_AndByHandles()
    {
        Assert.Equal("okButton_Click", await Handler("e5", "Click"));
        Assert.Equal("CancelButton_Click", await Handler("e6", "Click"));
        Assert.Equal("MainWindow_Loaded", await Handler("e0", "Loaded"));
        Assert.Null(await Handler("e6", "MouseEnter"));
        Assert.Null(await Handler("e3", "TextChanged"));
    }

    [Fact]
    public async Task AHandlerWiredByHandles_IsOpened_AndNotWiredAgain()
    {
        string xaml = await File.ReadAllTextAsync(view);
        string vb = await File.ReadAllTextAsync(code);
        JsonElement result = await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e6","name":"Click"}""");
        Assert.Equal(("CancelButton_Click", code), (result.GetProperty("handler").GetString(), result.GetProperty("codePath").GetString()));
        Assert.Equal((7, 17), (result.GetProperty("line").GetInt32(), result.GetProperty("column").GetInt32()));
        // The name in another case is the same method, as VB has it.
        result = await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e6","name":"Click","handler":"cancelbutton_click"}""");
        Assert.Equal(7, result.GetProperty("line").GetInt32());
        result = await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e0","name":"Loaded"}""");
        Assert.Equal(("MainWindow_Loaded", 11), (result.GetProperty("handler").GetString(), result.GetProperty("line").GetInt32()));

        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(xaml, await File.ReadAllTextAsync(view));
        Assert.Equal(vb, await File.ReadAllTextAsync(code));

        // Another handler would run beside the Handles one: refused, with what to do.
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e6","name":"Click","handler":"Other_Click"}"""));
        Assert.Contains("Handles clause", Editing.Peer.MessageOf(refused), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANewHandler_IsAVbStub_WiredByTheXaml_AndViewCodeFindsIt()
    {
        JsonElement result = await designer.Request("event/create", $$$"""{"documentId":{{{documentId}}},"componentId":"e3","name":"TextChanged"}""");
        Assert.Equal("userBox_TextChanged", result.GetProperty("handler").GetString());
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal("""
            Class MainWindow

                Private Sub okButton_Click(sender As Object, e As RoutedEventArgs)
                    status.Text = "Signed in as " & userBox.Text
                End Sub

                Private Sub CancelButton_Click(sender As Object, e As RoutedEventArgs) Handles cancelButton.Click
                    Close()
                End Sub

                Private Sub MainWindow_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
                    userBox.Focus()
                End Sub

                Private Sub userBox_TextChanged(sender As Object, e As TextChangedEventArgs)

                End Sub
            End Class

            """.ReplaceLineEndings("\n"), (await File.ReadAllTextAsync(code)).ReplaceLineEndings("\n"));
        Assert.Equal((15, 17), (result.GetProperty("line").GetInt32(), result.GetProperty("column").GetInt32()));
        Assert.Contains("<TextBox x:Name=\"userBox\" Margin=\"0,8,0,0\" TextChanged=\"userBox_TextChanged\"/>", await File.ReadAllTextAsync(view), StringComparison.Ordinal);
        Assert.Equal("userBox_TextChanged", await Handler("e3", "TextChanged"));

        JsonElement located = await designer.Request("code/locate", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal((code, 1, 7), (located.GetProperty("path").GetString(), located.GetProperty("line").GetInt32(), located.GetProperty("column").GetInt32()));
        located = await designer.Request("code/locate", $$$"""{"documentId":{{{documentId}}},"handler":"CANCELBUTTON_CLICK"}""");
        Assert.Equal(7, located.GetProperty("line").GetInt32());
    }

    // Review of PR 39: a Handles item needs the WithEvents field of the element's x:Name, so it follows a delete or a rename.
    [Fact]
    public async Task DeletingAnElement_RemovesItsHandlesItem_AndRenamingRenamesIt()
    {
        await designer.Request("property/set", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"],"name":"Name","text":"closeButton"}""");
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("Private Sub CancelButton_Click(sender As Object, e As RoutedEventArgs) Handles closeButton.Click\n", (await File.ReadAllTextAsync(code)).ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Equal("CancelButton_Click", await Handler("e6", "Click"));

        await designer.Request("component/delete", $$$"""{"documentId":{{{documentId}}},"componentIds":["e6"]}""");
        await designer.Request("document/save", $$$"""{"documentId":{{{documentId}}}}""");
        string vb = (await File.ReadAllTextAsync(code)).ReplaceLineEndings("\n");
        Assert.Contains("Private Sub CancelButton_Click(sender As Object, e As RoutedEventArgs)\n", vb, StringComparison.Ordinal);
        Assert.Contains("Handles Me.Loaded", vb, StringComparison.Ordinal);
        Assert.DoesNotContain("closeButton", vb, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Handles MyBase.Loaded", true, "Loaded", "OnLoad")]
    [InlineData("Handles MyClass.Loaded", true, "Loaded", "OnLoad")]
    [InlineData("Handles MyBase.Loaded", false, "Loaded", null)]
    [InlineData("Handles okButton.Click, OKBUTTON.MouseEnter", false, "MouseEnter", "OnLoad")]
    public void HandlesOnTheRoot_MyBaseAndMyClass_AreTheClass(string clause, bool isRoot, string eventName, string? expected)
    {
        string text = $"Class MainWindow\n    Private Sub OnLoad(sender As Object, e As RoutedEventArgs) {clause}\n    End Sub\nEnd Class\n";
        Assert.Equal(expected, WpfNT.Designer.Server.Editing.CodeBehind.HandlesHandler(text, "MainWindow", isRoot ? null : "okButton", isRoot, eventName));
    }

    [Theory]
    [InlineData("Handles okButton.Click, cancelButton.Click", new[] { "okButton", "cancelButton" }, new[] { "okButton" }, "Handles okButton.Click")]
    [InlineData("Handles CANCELBUTTON.Click", new[] { "cancelButton" }, new string[0], "")]
    [InlineData("Handles cancelButton.Click, cancelButton.MouseEnter", new[] { "cancelButton" }, new[] { "closeButton" }, "Handles closeButton.Click, closeButton.MouseEnter")]
    [InlineData("Handles Me.Loaded", new[] { "cancelButton" }, new string[0], null)]
    public void FollowNames_RemovesOrRenamesTheItems(string clause, string[] before, string[] after, string? expected)
    {
        string text = $"Class MainWindow\n    Private Sub H(sender As Object, e As RoutedEventArgs) {clause}\n    End Sub\nEnd Class\n";
        string? result = WpfNT.Designer.Server.Editing.CodeBehind.FollowNames(text, "MainWindow", before, after);
        Assert.Equal(expected is null ? null : $"Class MainWindow\n    Private Sub H(sender As Object, e As RoutedEventArgs){(expected.Length == 0 ? "" : " " + expected)}\n    End Sub\nEnd Class\n", result);
    }

    private async Task<string?> Handler(string componentId, string eventName)
    {
        JsonElement listed = await designer.Request("property/list", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{componentId}}}"]}""");
        JsonElement row = listed.GetProperty("events").EnumerateArray().Single(e => e.GetProperty("name").GetString() == eventName);
        return row.TryGetProperty("handler", out JsonElement handler) && handler.ValueKind == JsonValueKind.String ? handler.GetString() : null;
    }

    private static async Task BuildAsync(string project)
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
