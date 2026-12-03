// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 15e: "Define in" Application and a resource dictionary (resource/targets, resource/create targetPath), on a copy
/// of the CustomControls sample whose App.xaml merges a dictionary.
/// </summary>
public sealed class ExternalResourceTests : IAsyncLifetime
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="600" Height="400">
            <Button x:Name="ok" Canvas.Left="10" Canvas.Top="10" Width="100" Content="OK"/>
        </Canvas>
        """;

    private const string App = """
        <Application xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     xmlns:local="clr-namespace:CustomControls"
                     xmlns:empty="clr-namespace:CustomControls;assembly=">
            <Application.Resources>
                <ResourceDictionary>
                    <ResourceDictionary.MergedDictionaries>
                        <ResourceDictionary Source="Brushes.xaml"/>
                    </ResourceDictionary.MergedDictionaries>
                    <SolidColorBrush x:Key="Accent" Color="#FF2E8B57"/>
                    <empty:UpperCaseConverter x:Key="Upper2"/>
                    <local:UpperCaseConverter x:Key="Upper"/>
                </ResourceDictionary>
            </Application.Resources>
        </Application>
        """;

    private const string Brushes = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:local="clr-namespace:CustomControls;assembly=CustomControls">
            <DataTemplate x:Key="Row">
                <StackPanel Orientation="Horizontal">
                    <StackPanel.Resources>
                        <SolidColorBrush x:Key="RowBrush" Color="Navy"/>
                    </StackPanel.Resources>
                    <TextBlock Text="{Binding FullName}" Foreground="{StaticResource RowBrush}"/>
                </StackPanel>
            </DataTemplate>
            <DataTemplate x:Key="Badged">
                <local:Badge/>
            </DataTemplate>
            <SolidColorBrush x:Key="Muted" Color="Gray"/>
            <local:UpperCaseConverter x:Key="Shout"/>
        </ResourceDictionary>
        """;

    private readonly string projectDir = Path.Combine(Golden.RepoRoot, "artifacts", "test-projects", Guid.NewGuid().ToString("N"));
    private TestServer server = null!;
    private Peer designer = null!;
    private int documentId;
    private string view = null!;

    public async Task InitializeAsync()
    {
        string source = Path.Combine(Golden.RepoRoot, "samples", "CustomControls");
        Directory.CreateDirectory(projectDir);
        foreach (string file in Directory.GetFiles(source, "*.cs").Concat(Directory.GetFiles(source, "*.csproj")).Concat(Directory.GetFiles(source, "*.xaml")).Concat(Directory.GetFiles(source, "*.png")))
        {
            File.Copy(file, Path.Combine(projectDir, Path.GetFileName(file)));
        }

        await File.WriteAllTextAsync(Path.Combine(projectDir, "App.xaml"), App.ReplaceLineEndings("\n"));
        await File.WriteAllTextAsync(Path.Combine(projectDir, "Brushes.xaml"), Brushes.ReplaceLineEndings("\n"));
        string project = Path.Combine(projectDir, "CustomControls.csproj");
        await BuildAsync(project);
        view = Path.Combine(projectDir, "Orders.xaml");
        await File.WriteAllTextAsync(view, View.ReplaceLineEndings("\n"));
        server = await TestServer.StartAsync(project);
        designer = await Peer.ConnectAsync(server);
        documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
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

    private string AppPath => Path.Combine(projectDir, "App.xaml");

    private string BrushesPath => Path.Combine(projectDir, "Brushes.xaml");

    private async Task<string> Text() =>
        (await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");

    private async Task<string> ButtonId()
    {
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("nodes").EnumerateArray()];
        return nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == "ok").GetProperty("componentId").GetString()!;
    }

    private async Task<string?> Create(string kind, string target, string extra = "")
    {
        JsonElement result = await designer.Request("resource/create", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await ButtonId()}}}","kind":"{{{kind}}}","targetPath":{{{JsonSerializer.Serialize(target)}}}{{{extra}}}}""");
        return result.TryGetProperty("key", out JsonElement key) ? key.GetString() : null;
    }

    [Fact]
    public async Task TheTargetsAreThisDocumentTheApplicationAndItsDictionaries()
    {
        JsonElement[] targets = [.. (await designer.Request("resource/targets", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("targets").EnumerateArray()];
        Assert.Equal(["document", "application", "dictionary"], targets.Select(t => t.GetProperty("kind").GetString()));
        Assert.Equal(["This document", "Application", "Brushes.xaml"], targets.Select(t => t.GetProperty("name").GetString()));
        Assert.Equal(Path.GetFullPath(AppPath), targets[1].GetProperty("path").GetString(), ignoreCase: true);
        Assert.Equal(Path.GetFullPath(BrushesPath), targets[2].GetProperty("path").GetString(), ignoreCase: true);
    }

    [Fact]
    public async Task AStyleDefinedInTheApplicationGoesIntoAppXaml()
    {
        Assert.Equal("ButtonStyle1", await Create("styleEmpty", AppPath));

        // App.xaml: into the explicit ResourceDictionary, after what is there, as one minimal edit.
        string app = (await File.ReadAllTextAsync(AppPath)).ReplaceLineEndings("\n");
        Assert.Equal(App.ReplaceLineEndings("\n").Replace(
            "            <local:UpperCaseConverter x:Key=\"Upper\"/>\n",
            "            <local:UpperCaseConverter x:Key=\"Upper\"/>\n            <Style x:Key=\"ButtonStyle1\" TargetType=\"{x:Type Button}\"/>\n",
            StringComparison.Ordinal), app);

        // The document only refers to it.
        string text = await Text();
        Assert.Contains("<Button x:Name=\"ok\" Canvas.Left=\"10\" Canvas.Top=\"10\" Width=\"100\" Content=\"OK\" Style=\"{DynamicResource ButtonStyle1}\"/>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Canvas.Resources", text, StringComparison.Ordinal);

        // A second one gets the next key, counting App.xaml's keys.
        Assert.Equal("ButtonStyle2", await Create("styleEmpty", AppPath));
    }

    [Fact]
    public async Task AValueConvertedIntoADictionaryDeclaresSysThere()
    {
        Assert.Equal("ButtonWidth", await Create("convert", BrushesPath, ",\"propertyName\":\"Width\",\"key\":\"ButtonWidth\""));
        string brushes = (await File.ReadAllTextAsync(BrushesPath)).ReplaceLineEndings("\n");
        Assert.Contains("xmlns:sys=\"clr-namespace:System;assembly=mscorlib\"", brushes, StringComparison.Ordinal);
        Assert.Contains("    <local:UpperCaseConverter x:Key=\"Shout\"/>\n    <sys:Double x:Key=\"ButtonWidth\">100</sys:Double>\n</ResourceDictionary>", brushes, StringComparison.Ordinal);
        Assert.Contains("Width=\"{StaticResource ButtonWidth}\"", await Text(), StringComparison.Ordinal);

        // A key the dictionary already has is not reused.
        Assert.Equal("Muted1", await Create("convert", BrushesPath, ",\"propertyName\":\"Content\",\"key\":\"Muted\""));
    }

    [Fact]
    public async Task OnlyTheListedFilesCanBeWritten()
    {
        string other = Path.Combine(projectDir, "BadgeView.xaml");
        Assert.Equal(-32602, await designer.ErrorOf("resource/create", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await ButtonId()}}}","kind":"styleEmpty","targetPath":{{{JsonSerializer.Serialize(other)}}}}"""));
        Assert.Equal(-32602, await designer.ErrorOf("resource/create", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await ButtonId()}}}","kind":"styleEmpty","targetPath":"C:\\Windows\\win.ini"}"""));
    }

    [Fact]
    public async Task EditACopyOfAnItemTemplateOfADictionaryCopiesItsTextWithItsBindings()
    {
        // Phase 16q: the template is in Brushes.xaml (merged into App.xaml); the copy is its text, under the new key, and
        // keeps the binding and the key of its own inner resource (XamlWriter would write the bindings' current values).
        string list = Path.Combine(projectDir, "Rows.xaml");
        await File.WriteAllTextAsync(list, """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="400" Height="300">
                <ListBox x:Name="rows" ItemTemplate="{StaticResource Row}" Width="200" Height="100"/>
                <ListBox x:Name="badges" ItemTemplate="{StaticResource Badged}" Width="200" Height="100" Canvas.Top="120"/>
            </Canvas>
            """.ReplaceLineEndings("\n"));
        int doc = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(list)}}}}""")).GetProperty("documentId").GetInt32();
        async Task<string> Id(string name) =>
            (await designer.Request("document/outline", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("nodes").EnumerateArray()
                .Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == name).GetProperty("componentId").GetString()!;

        JsonElement result = await designer.Request("resource/create", $$$"""{"documentId":{{{doc}}},"componentId":"{{{await Id("rows")}}}","kind":"templateCopy","templateProperty":"ItemTemplate"}""");
        Assert.Equal("DataTemplate1", result.GetProperty("key").GetString());
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString()!.ReplaceLineEndings("\n");
        Assert.True(text.Contains("""
                <Canvas.Resources>
                    <DataTemplate x:Key="DataTemplate1">
                        <StackPanel Orientation="Horizontal">
                            <StackPanel.Resources>
                                <SolidColorBrush x:Key="RowBrush" Color="Navy"/>
                            </StackPanel.Resources>
                            <TextBlock Text="{Binding FullName}" Foreground="{StaticResource RowBrush}"/>
                        </StackPanel>
                    </DataTemplate>
                </Canvas.Resources>
            """.ReplaceLineEndings("\n"), StringComparison.Ordinal), text);
        Assert.Contains("ItemTemplate=\"{DynamicResource DataTemplate1}\"", text, StringComparison.Ordinal);

        // A template that uses a prefix this document does not declare would not read the same here: refused, nothing written.
        string badges = await Id("badges");
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            designer.Request("resource/create", $$$"""{"documentId":{{{doc}}},"componentId":"{{{badges}}}","kind":"templateCopy","templateProperty":"ItemTemplate"}"""));
        Assert.Contains("uses the prefix 'local'", Peer.MessageOf(refused), StringComparison.Ordinal);
        Assert.Contains("ItemTemplate=\"{StaticResource Badged}\"", (await designer.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    // Phase 16q with 16g: in an IDE host, Edit a Copy reads the dictionary from the IDE's unsaved buffer.
    [Fact]
    public async Task InAnIdeHostEditACopyOfAnItemTemplateReadsTheDictionarysBuffer()
    {
        string list = Path.Combine(projectDir, "Rows.xaml");
        await File.WriteAllTextAsync(list, """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="400" Height="300">
                <ListBox x:Name="rows" ItemTemplate="{StaticResource Row}" Width="200" Height="100"/>
            </Canvas>
            """.ReplaceLineEndings("\n"));
        int doc = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(list)}}}}""")).GetProperty("documentId").GetInt32();
        string rows = (await designer.Request("document/outline", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("nodes").EnumerateArray()
            .Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == "rows").GetProperty("componentId").GetString()!;
        string disk = await File.ReadAllTextAsync(BrushesPath);
        string buffer = disk.Replace("{Binding FullName}", "{Binding NickName}", StringComparison.Ordinal);
        using FakeIde ide = await FakeIde.ConnectAsync(server, doc, new Dictionary<string, string> { [BrushesPath] = buffer });

        await designer.Request("resource/create", $$$"""{"documentId":{{{doc}}},"componentId":"{{{rows}}}","kind":"templateCopy","templateProperty":"ItemTemplate"}""");
        string text = (await designer.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString()!;
        Assert.Contains("<TextBlock Text=\"{Binding NickName}\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("FullName", text, StringComparison.Ordinal);
        Assert.Contains(BrushesPath, ide.Reads);
    }

    // Phase 16g: undo across files (standalone: the designer's own history).
    [Fact]
    public async Task UndoRemovesBothTheReferenceAndTheResourceAndRedoWritesBoth()
    {
        string app = await File.ReadAllTextAsync(AppPath);
        string view = await Text();
        Assert.Equal("ButtonStyle1", await Create("styleEmpty", AppPath));
        string appWith = await File.ReadAllTextAsync(AppPath);
        string viewWith = await Text();
        Assert.Contains("ButtonStyle1", appWith, StringComparison.Ordinal);

        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(view, await Text());
        Assert.Equal(app, await File.ReadAllTextAsync(AppPath));
        await designer.WaitFor("document/sourceChanged", p => p.GetProperty("path").GetString() == AppPath && p.GetProperty("edits")[0].GetProperty("newText").GetString() == string.Empty);

        await designer.Request("redo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(viewWith, await Text());
        Assert.Equal(appWith, await File.ReadAllTextAsync(AppPath));

        // And once more back: the linked step survives a redo.
        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(app, await File.ReadAllTextAsync(AppPath));
    }

    [Fact]
    public async Task UndoSkipsTheOtherFileWhenItChangedSinceWithAWarning()
    {
        string view = await Text();
        Assert.Equal("ButtonWidth", await Create("convert", BrushesPath, ",\"propertyName\":\"Width\",\"key\":\"ButtonWidth\""));
        // The user edits the dictionary after the step: undo must not overwrite that.
        string edited = (await File.ReadAllTextAsync(BrushesPath)).Replace("Color=\"Gray\"", "Color=\"Silver\"", StringComparison.Ordinal);
        await File.WriteAllTextAsync(BrushesPath, edited);

        await designer.Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(view, await Text());
        Assert.Equal(edited, await File.ReadAllTextAsync(BrushesPath));
        JsonElement update = await designer.WaitFor("diagnostics/update", p => p.GetProperty("diagnostics").EnumerateArray().Any(d => d.GetProperty("code").GetString() == "linked-file"));
        JsonElement warning = update.GetProperty("diagnostics").EnumerateArray().First(d => d.GetProperty("code").GetString() == "linked-file");
        Assert.Equal("warning", warning.GetProperty("severity").GetString());
        Assert.Equal(BrushesPath, warning.GetProperty("path").GetString());
        Assert.Contains("Brushes.xaml changed since", warning.GetProperty("message").GetString(), StringComparison.Ordinal);

        // Redo writes the reference again and leaves the edited dictionary alone too.
        await designer.Request("redo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Contains("{StaticResource ButtonWidth}", await Text(), StringComparison.Ordinal);
        Assert.Equal(edited, await File.ReadAllTextAsync(BrushesPath));
    }

    // Phase 16g: a clr-namespace without an assembly names the project's assembly, in App.xaml (above) and documents.
    [Fact]
    public async Task ADocumentsClrNamespaceWithoutAnAssemblyNamesTheProject()
    {
        string badge = Path.Combine(projectDir, "Local.xaml");
        await File.WriteAllTextAsync(badge, """
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:local="clr-namespace:CustomControls"
                    Width="200" Height="100">
                <local:Badge x:Name="badge"/>
            </Canvas>
            """);
        JsonElement opened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(badge)}}}}""");
        Assert.DoesNotContain(opened.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("severity").GetString() is "error" or "warning");
        JsonElement[] nodes = [.. (await designer.Request("document/outline", $$$"""{"documentId":{{{opened.GetProperty("documentId").GetInt32()}}}}""")).GetProperty("nodes").EnumerateArray()];
        Assert.Contains(nodes, n => n.GetProperty("typeName").GetString() == "local:Badge");

        // An empty `;assembly=` names the project too.
        string empty = Path.Combine(projectDir, "Empty.xaml");
        await File.WriteAllTextAsync(empty, File.ReadAllText(badge).Replace("clr-namespace:CustomControls\"", "clr-namespace:CustomControls;assembly=\"", StringComparison.Ordinal));
        JsonElement emptyOpened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(empty)}}}}""");
        Assert.DoesNotContain(emptyOpened.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("severity").GetString() is "error" or "warning");

        // A XAML file outside the project's folder (another project's) keeps its own mapping: not this project's.
        string elsewhere = Directory.CreateTempSubdirectory("designer-other-project-").FullName;
        try
        {
            string foreign = Path.Combine(elsewhere, "Foreign.xaml");
            await File.WriteAllTextAsync(foreign, File.ReadAllText(badge));
            JsonElement foreignOpened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(foreign)}}}}""");
            Assert.Contains(foreignOpened.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("severity").GetString() is "error" or "warning");
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    // Phase 16g: the project's reload after App.xaml changed fails: the step stands, the clients see it, a warning says so.
    [Fact]
    public async Task AFailedReloadAfterTheFileChangedKeepsTheStepAndWarns()
    {
        int reloads = 0;
        await using TestServer failing = await TestServer.StartAsync(Path.Combine(projectDir, "CustomControls.csproj"), projectReloadHook: () => ++reloads == 1 ? throw new InvalidOperationException("the surface host could not start") : Task.CompletedTask);
        using Peer page = await Peer.ConnectAsync(failing);
        int doc = (await page.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(view)}}}}""")).GetProperty("documentId").GetInt32();
        JsonElement[] nodes = [.. (await page.Request("document/outline", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("nodes").EnumerateArray()];
        string button = nodes.Single(n => n.TryGetProperty("name", out JsonElement nm) && nm.GetString() == "ok").GetProperty("componentId").GetString()!;
        JsonElement created = await page.Request("resource/create", $$$"""{"documentId":{{{doc}}},"componentId":"{{{button}}}","kind":"styleEmpty","targetPath":{{{JsonSerializer.Serialize(AppPath)}}}}""");
        Assert.Equal("ButtonStyle1", created.GetProperty("key").GetString());
        Assert.Contains("ButtonStyle1", await File.ReadAllTextAsync(AppPath), StringComparison.Ordinal);
        await page.WaitFor("document/sourceChanged", p => p.GetProperty("path").GetString() == view && p.GetProperty("edits")[0].GetProperty("newText").GetString()!.Contains("ButtonStyle1", StringComparison.Ordinal));
        JsonElement update = await page.WaitFor("diagnostics/update", p => p.GetProperty("diagnostics").EnumerateArray().Any(d => d.GetProperty("code").GetString() == "linked-file"));
        Assert.Contains(update.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("message").GetString()!.Contains("could not reload", StringComparison.Ordinal));

        // The step is linked: undo takes both back.
        await page.Request("undo", $$$"""{"documentId":{{{doc}}}}""");
        string text = (await page.Request("document/text", $$$"""{"documentId":{{{doc}}}}""")).GetProperty("text").GetString()!;
        Assert.DoesNotContain("ButtonStyle1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ButtonStyle1", await File.ReadAllTextAsync(AppPath), StringComparison.Ordinal);
    }

    // Phase 16g: the binding editor's converters include the application's, with the file each is defined in.
    [Fact]
    public async Task ConvertersFromAppXamlAndItsMergedDictionariesAreListedWithTheirSource()
    {
        JsonElement[] resources = [.. (await designer.Request("binding/resources", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await ButtonId()}}}"}""")).GetProperty("resources").EnumerateArray()];
        JsonElement upper = resources.SingleOrDefault(r => r.GetProperty("key").GetString() == "Upper");
        Assert.True(upper.ValueKind != JsonValueKind.Undefined, string.Join(", ", resources.Select(r => r.ToString())));
        Assert.True(upper.GetProperty("isConverter").GetBoolean());
        Assert.Equal("App.xaml", upper.GetProperty("source").GetString());
        Assert.Equal("UpperCaseConverter", upper.GetProperty("typeName").GetString());
        // `;assembly=` with nothing after it names the project too.
        Assert.True(resources.Single(r => r.GetProperty("key").GetString() == "Upper2").GetProperty("isConverter").GetBoolean());
        JsonElement shout = resources.Single(r => r.GetProperty("key").GetString() == "Shout");
        Assert.True(shout.GetProperty("isConverter").GetBoolean());
        Assert.Equal("Brushes.xaml", shout.GetProperty("source").GetString());
        JsonElement accent = resources.Single(r => r.GetProperty("key").GetString() == "Accent");
        Assert.False(accent.GetProperty("isConverter").GetBoolean());
        Assert.Equal("App.xaml", accent.GetProperty("source").GetString());
    }

    // Phase 16g: in an IDE host, App.xaml is read from the IDE's buffer and edited there, with the document's edit.
    [Fact]
    public async Task InAnIdeHostTheResourceGoesIntoTheBufferWithTheDocumentsEditAsOneStep()
    {
        string disk = await File.ReadAllTextAsync(AppPath);
        // The IDE's buffer of App.xaml has an unsaved resource the disk does not.
        string buffer = disk.Replace("<local:UpperCaseConverter x:Key=\"Upper\"/>", "<local:UpperCaseConverter x:Key=\"Upper\"/>\n                    <Style x:Key=\"ButtonStyle1\"/>", StringComparison.Ordinal);
        using FakeIde ide = await FakeIde.ConnectAsync(server, documentId, new Dictionary<string, string> { [AppPath] = buffer });
        string view = await Text();

        // The key counts the buffer's keys: ButtonStyle1 is taken there.
        Assert.Equal("ButtonStyle2", await Create("styleEmpty", AppPath));
        Assert.Equal(disk, await File.ReadAllTextAsync(AppPath)); // nothing written on disk

        Assert.Equal([AppPath], ide.Reads);
        JsonElement edit = Assert.Single(ide.Edits);
        Assert.Equal(AppPath, edit.GetProperty("path").GetString());
        Assert.Equal(documentId, edit.GetProperty("documentId").GetInt32());
        Assert.Equal(DesignerSessionHash(buffer), edit.GetProperty("baseHash").GetString());
        string after = Apply(buffer, edit.GetProperty("edits"));
        Assert.Contains("<Style x:Key=\"ButtonStyle2\" TargetType=\"{x:Type Button}\"/>", after, StringComparison.Ordinal);
        Assert.Equal(await Text(), Apply(view, edit.GetProperty("documentEdits")));

        // The surface host shows App.xaml's unsaved buffer: the buffer's resources, not the disk's, are in effect.
        JsonElement[] resources = [.. (await designer.Request("binding/resources", $$$"""{"documentId":{{{documentId}}},"componentId":"{{{await ButtonId()}}}"}""")).GetProperty("resources").EnumerateArray()];
        Assert.Contains(resources, r => r.GetProperty("key").GetString() == "ButtonStyle1" && r.GetProperty("source").GetString() == "App.xaml");
        Assert.Contains(resources, r => r.GetProperty("key").GetString() == "ButtonStyle2" && r.GetProperty("source").GetString() == "App.xaml");
        Assert.DoesNotContain("ButtonStyle", await File.ReadAllTextAsync(AppPath), StringComparison.Ordinal);

        // The document's edit came with the file's, not as document/sourceChanged; the designer page still gets that.
        Assert.DoesNotContain(ide.Notifications, n => n.Method == "document/sourceChanged");
        await designer.WaitFor("document/sourceChanged", p => p.GetProperty("path").GetString() != AppPath && p.GetProperty("edits")[0].GetProperty("newText").GetString()!.Contains("ButtonStyle2", StringComparison.Ordinal));
    }

    private static string Apply(string text, JsonElement edits)
    {
        foreach (JsonElement e in edits.EnumerateArray())
        {
            int start = e.GetProperty("start").GetInt32();
            text = text[..start] + e.GetProperty("newText").GetString() + text[(start + e.GetProperty("length").GetInt32())..];
        }

        return text;
    }

    private static string DesignerSessionHash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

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
