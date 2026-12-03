// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16f: completion in the split view's XAML pane (<c>xaml/complete</c>). The text is sent as the pane shows it
/// (half-typed XAML included) with the caret at <c>|</c>; the document is a view of samples/CustomControls, so the
/// project's controls are offered under the document's <c>local</c> prefix.
/// </summary>
public sealed class CompletionTests : IAsyncLifetime
{
    private const string View = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              xmlns:local="clr-namespace:CustomControls;assembly=CustomControls">
            <Grid.Resources>
                <SolidColorBrush x:Key="Ink" Color="Black"/>
                <Style x:Key="Plain" TargetType="Button"/>
            </Grid.Resources>
            <StackPanel>
                <StackPanel.Resources>
                    <SolidColorBrush x:Key="Inner" Color="Red"/>
                </StackPanel.Resources>
                <Button Content="OK"/>
            </StackPanel>
            <Border Background="{StaticResource Ink}"/>
            <local:Badge Level="5"/>
        </Grid>
        """;

    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private readonly string settings = Directory.CreateTempSubdirectory("designer-completion-settings-").FullName;
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;

    public async Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source, "*.cs").Concat(Directory.GetFiles(source, "*.csproj")).Concat(Directory.GetFiles(source, "*.xaml")).Concat(Directory.GetFiles(source, "*.png")))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        string project = Path.Combine(projectDir, "CustomControls.csproj");
        await BuildAsync(project);
        string view = Path.Combine(projectDir, "Completion.xaml");
        await File.WriteAllTextAsync(view, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync(project, settingsDir: settings);
        designer = await Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
    }

    public async Task DisposeAsync()
    {
        designer.Dispose();
        await server.DisposeAsync();
        foreach (string dir in new[] { projectDir, settings })
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // A build server may still hold a file; the directory is under artifacts/.
            }
        }
    }

    [Fact]
    public async Task AfterALessThanTheToolboxsElementsAreOfferedWithTheDocumentsPrefixes()
    {
        // A control added with Choose Items (Phase 16o) is offered too.
        JsonElement choices = await designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}}}""");
        string chosen = choices.GetProperty("controls").EnumerateArray()
            .First(c => !c.GetProperty("chosen").GetBoolean() && c.GetProperty("id").GetString()!.StartsWith("wpf:", StringComparison.Ordinal)).GetProperty("id").GetString()!;
        await designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}},"add":["{{{chosen}}}"]}""");

        JsonElement[] toolbox = [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()];
        string[] expected = [.. toolbox
            .Select(i => (i.GetProperty("id").GetString()!.StartsWith("project:", StringComparison.Ordinal) ? "local:" : string.Empty) + i.GetProperty("displayName").GetString())
            .Distinct()
            .Order(StringComparer.OrdinalIgnoreCase)];
        Assert.Contains("local:Badge", expected);
        Assert.Contains(chosen[4..], expected);
        Assert.Contains("Calendar", expected); // one of 16o's new built-in items

        (Item[] items, int start, int length, string text) = await Complete(View.Replace("<Button Content=\"OK\"/>", "<Bu|", StringComparison.Ordinal));
        Assert.Equal(expected, items.Select(i => i.Label));
        Assert.All(items, i => Assert.Equal("element", i.Kind));
        Assert.All(items, i => Assert.Equal(i.Label, i.InsertText));
        Assert.Equal(text.IndexOf("<Bu", StringComparison.Ordinal) + 1, start);
        Assert.Equal(2, length);
    }

    [Fact]
    public async Task InAStartTagTheTypesAttributesAndTheParentPanelsAttachedPropertiesAreOffered()
    {
        (Item[] items, int start, int length, string text) = await Complete(View.Replace("<Border Background", "<Border |Background", StringComparison.Ordinal));
        Assert.Equal(text.IndexOf("<Border ", StringComparison.Ordinal) + "<Border ".Length, start);
        Assert.Equal(0, length);

        // The parent is a Grid: its attached properties and Panel's, exactly.
        Assert.Equal(["Grid.Column", "Grid.ColumnSpan", "Grid.IsSharedSizeScope", "Grid.Row", "Grid.RowSpan", "Panel.ZIndex"], items.Where(i => i.Kind == "attachedProperty").Select(i => i.Label));
        Assert.Equal(["x:Name"], items.Where(i => i.Kind == "directive").Select(i => i.Label));
        Item width = Assert.Single(items, i => i.Label == "Width");
        Assert.Equal(("property", "Width=\"\"", 7), (width.Kind, width.InsertText, width.CaretOffset));
        Assert.Contains(items, i => i.Label == "BorderThickness" && i.Kind == "property");
        Assert.Contains(items, i => i.Label == "Loaded" && i.Kind == "event");
        // Attributes the tag has already are not offered again; read-only properties never are.
        Assert.DoesNotContain(items, i => i.Label == "Background");
        Assert.DoesNotContain(items, i => i.Label == "ActualWidth");

        // A typed part of a name is replaced; a project control gets its own properties; a StackPanel parent has only Panel's.
        (items, start, length, text) = await Complete(View.Replace("<Button Content=\"OK\"/>", "<local:Badge Le|", StringComparison.Ordinal));
        Assert.Equal(text.IndexOf(" Le", StringComparison.Ordinal) + 1, start);
        Assert.Equal(2, length);
        Assert.Contains(items, i => i.Label == "Level" && i.Kind == "property");
        Assert.Equal(["Panel.ZIndex"], items.Where(i => i.Kind == "attachedProperty").Select(i => i.Label));

        // Inside Resources, x:Key is offered too.
        (items, _, _, _) = await Complete(View.Replace("<Style x:Key", "<Style |x:Key", StringComparison.Ordinal));
        Assert.Equal(["x:Name"], items.Where(i => i.Kind == "directive").Select(i => i.Label)); // x:Key is there already
        (items, _, _, _) = await Complete(View.Replace("<Style x:Key=\"Plain\"", "<Style |", StringComparison.Ordinal));
        Assert.Equal(["x:Key", "x:Name"], items.Where(i => i.Kind == "directive").Select(i => i.Label));
    }

    [Fact]
    public async Task InAValueTheEnumerationOrStandardValuesAreOffered()
    {
        (Item[] items, int start, int length, string text) = await Complete(View.Replace("<Border Background", "<Border HorizontalAlignment=\"|\" Background", StringComparison.Ordinal));
        Assert.Equal(["Left", "Center", "Right", "Stretch"], items.Select(i => i.Label));
        Assert.All(items, i => Assert.Equal("value", i.Kind));
        Assert.Equal(text.IndexOf("HorizontalAlignment=\"", StringComparison.Ordinal) + "HorizontalAlignment=\"".Length, start);
        Assert.Equal(0, length);

        // The typed part of the value is replaced.
        (items, start, length, text) = await Complete(View.Replace("Content=\"OK\"", "Visibility=\"Co|", StringComparison.Ordinal));
        Assert.Equal(["Visible", "Hidden", "Collapsed"], items.Select(i => i.Label));
        Assert.Equal((text.IndexOf("Visibility=\"", StringComparison.Ordinal) + "Visibility=\"".Length, 2), (start, length));

        (items, _, _, _) = await Complete(View.Replace("Content=\"OK\"", "IsEnabled=\"|\"", StringComparison.Ordinal));
        Assert.Equal(["True", "False"], items.Select(i => i.Label));

        // An attached property's values come from its owner.
        (items, _, _, _) = await Complete(View.Replace("<Button Content=\"OK\"/>", "<DockPanel><Button DockPanel.Dock=\"|\"/></DockPanel>", StringComparison.Ordinal));
        Assert.Equal(["Left", "Top", "Right", "Bottom"], items.Select(i => i.Label));

        // A property without standard values offers nothing.
        (items, _, _, _) = await Complete(View.Replace("Content=\"OK\"", "Width=\"|\"", StringComparison.Ordinal));
        Assert.Empty(items);
    }

    [Fact]
    public async Task AStaticResourceOffersTheKeysInScope()
    {
        // In the StackPanel: its own resources and the Grid's, nearest scope first in the source, listed by name.
        (Item[] items, int start, int length, string text) = await Complete(View.Replace("Content=\"OK\"", "Background=\"{StaticResource |", StringComparison.Ordinal));
        Assert.Equal(["Ink", "Inner", "Plain"], items.Select(i => i.Label));
        Assert.All(items, i => Assert.Equal("resource", i.Kind));
        Assert.Equal("Ink}", items[0].InsertText);
        Assert.Equal((text.IndexOf("{StaticResource ", StringComparison.Ordinal) + "{StaticResource ".Length, 0), (start, length));

        // After the StackPanel its resources are out of scope; a closing brace already there is not written again.
        (items, start, length, text) = await Complete(View.Replace("{StaticResource Ink}", "{StaticResource I|nk}", StringComparison.Ordinal));
        Assert.Equal(["Ink", "Plain"], items.Select(i => i.Label));
        Assert.Equal("Ink", items[0].InsertText);
        Assert.Equal((text.IndexOf("{StaticResource I", StringComparison.Ordinal) + "{StaticResource ".Length, 1), (start, length));

        // Inside a markup extension nested in another (a Binding's converter), the keys too.
        (items, start, length, text) = await Complete(View.Replace("Content=\"OK\"", "Content=\"{Binding Name, Converter={StaticResource |}}\"", StringComparison.Ordinal));
        Assert.Equal(["Ink", "Inner", "Plain"], items.Select(i => i.Label));
        Assert.Equal("Ink", items[0].InsertText);
        Assert.Equal((text.IndexOf("={StaticResource ", StringComparison.Ordinal) + "={StaticResource ".Length, 0), (start, length));
        (items, _, _, _) = await Complete(View.Replace("Content=\"OK\"", "Content=\"{Binding Name, Converter={|}\"", StringComparison.Ordinal));
        Assert.Contains(items, i => i.Label == "StaticResource" && i.Kind == "markupExtension");

        // After { the markup extensions.
        (items, _, _, _) = await Complete(View.Replace("Content=\"OK\"", "Background=\"{|", StringComparison.Ordinal));
        Assert.Equal(["Binding", "DynamicResource", "RelativeSource", "StaticResource", "TemplateBinding", "x:Null", "x:Static", "x:Type"], items.Select(i => i.Label));
    }

    [Fact]
    public async Task AfterLessThanSlashTheOpenElementIsClosed()
    {
        (Item[] items, int start, int length, string text) = await Complete(View.Replace("<Button Content=\"OK\"/>\n    </StackPanel>", "<Button Content=\"OK\"/>\n    </|", StringComparison.Ordinal));
        Item close = Assert.Single(items);
        Assert.Equal(("closingTag", "StackPanel", "StackPanel>"), (close.Kind, close.Label, close.InsertText));
        Assert.Equal((text.IndexOf("</\n", StringComparison.Ordinal) + 2, 0), (start, length));

        // A typed part is replaced, and a > already there is not written again; a property element closes as written.
        (items, start, length, _) = await Complete(View.Replace("</Grid.Resources>", "</Gr|>", StringComparison.Ordinal));
        close = Assert.Single(items);
        Assert.Equal(("Grid.Resources", "Grid.Resources"), (close.Label, close.InsertText));
        Assert.Equal(2, length);
    }

    [Fact]
    public async Task ANameIsReplacedWholeWhenAskedForOrClosingATag()
    {
        // </StackPa|nel>: the whole name, and the > that is there stays (typed or asked for).
        (Item[] items, int start, int length, string text) = await Complete(View.Replace("    </StackPanel>", "    </StackPa|nel>", StringComparison.Ordinal));
        Item close = Assert.Single(items);
        Assert.Equal("StackPanel", close.InsertText);
        Assert.Equal((text.IndexOf("</StackPanel>", StringComparison.Ordinal) + 2, "StackPanel".Length), (start, length));

        // <Bu|tton asked for (Ctrl+Space): the whole element name; typed, only what is before the caret.
        (_, start, length, text) = await Complete(View.Replace("<Button Content", "<Bu|tton Content", StringComparison.Ordinal), explicitly: true);
        Assert.Equal((text.IndexOf("<Button Content", StringComparison.Ordinal) + 1, "Button".Length), (start, length));
        (_, start, length, text) = await Complete(View.Replace("<Button Content", "<Bu|tton Content", StringComparison.Ordinal));
        Assert.Equal((text.IndexOf("<Button Content", StringComparison.Ordinal) + 1, 2), (start, length));

        // Typing < before a word in text (Hello <|world) replaces nothing of the word.
        (items, start, length, text) = await Complete(View.Replace("<Button Content=\"OK\"/>", "<TextBlock>Hello <|world</TextBlock>", StringComparison.Ordinal));
        Assert.Contains(items, i => i.Label == "Button");
        Assert.Equal((text.IndexOf("<world", StringComparison.Ordinal) + 1, 0), (start, length));

        // Con|tent="OK" asked for: the whole attribute name, without a second ="" before the value that is there.
        (items, start, length, text) = await Complete(View.Replace("Content=\"OK\"", "Con|tent=\"OK\"", StringComparison.Ordinal), explicitly: true);
        Assert.Equal((text.IndexOf("Content=\"OK\"", StringComparison.Ordinal), "Content".Length), (start, length));
        Item content = Assert.Single(items, i => i.Label == "Content");
        Assert.Equal(("Content", null), (content.InsertText, content.CaretOffset));
    }

    [Fact]
    public async Task NothingIsOfferedInTextOrComments()
    {
        (Item[] items, _, _, _) = await Complete(View.Replace("<Button Content=\"OK\"/>", "<!-- <Bu| -->", StringComparison.Ordinal));
        Assert.Empty(items);
        (items, _, _, _) = await Complete(View.Replace("<Button Content=\"OK\"/>", "<TextBlock>Hel|lo</TextBlock>", StringComparison.Ordinal));
        Assert.Empty(items);

        // Without text, the document's own text is used; an offset outside it is refused.
        JsonElement own = await designer.Request("xaml/complete", $$$"""{"documentId":{{{documentId}}},"offset":{{{View.ReplaceLineEndings("\n").IndexOf("<StackPanel>", StringComparison.Ordinal) + 3}}}}""");
        Assert.Contains(own.GetProperty("items").EnumerateArray(), i => i.GetProperty("label").GetString() == "StackPanel");
        Assert.NotEqual(0, await designer.ErrorOf("xaml/complete", $$$"""{"documentId":{{{documentId}}},"offset":100000}"""));
    }

    private async Task<(Item[] Items, int Start, int Length, string Text)> Complete(string marked, bool explicitly = false)
    {
        marked = marked.ReplaceLineEndings("\n");
        int offset = marked.IndexOf('|', StringComparison.Ordinal);
        string text = marked.Remove(offset, 1);
        JsonElement result = await designer.Request("xaml/complete", $$$"""{"documentId":{{{documentId}}},"offset":{{{offset}}},"text":{{{JsonSerializer.Serialize(text)}}}{{{(explicitly ? ",\"explicit\":true" : string.Empty)}}}}""");
        Item[] items = [.. result.GetProperty("items").EnumerateArray().Select(i => new Item(
            i.GetProperty("kind").GetString()!,
            i.GetProperty("label").GetString()!,
            i.GetProperty("insertText").GetString()!,
            i.TryGetProperty("caretOffset", out JsonElement caret) ? caret.GetInt32() : null))];
        return (items, result.GetProperty("replaceStart").GetInt32(), result.GetProperty("replaceLength").GetInt32(), text);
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

    private sealed record Item(string Kind, string Label, string InsertText, int? CaretOffset);
}
