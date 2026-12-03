// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net.WebSockets;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16e: the DataGrid columns editor writes each of Visual Studio's column types with its own bindings and changes a
/// column's type with a minimal edit; the Items editor's "Add another item" type list adds items of any toolbox type.
/// Driven through the streamed editor surface, as a person does: the type list is at 320,8 (192 x 184), selected with
/// a click on its first row and the arrow keys; Add at 216,8, Change type at 216,136; the items list at 8,40.
/// </summary>
public sealed class CollectionEditorTests : IAsyncLifetime
{
    private const string View = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              Width="400" Height="300">
            <DataGrid x:Name="grid" AutoGenerateColumns="False" Height="150" VerticalAlignment="Top">
                <DataGrid.Columns>
                    <DataGridTextColumn Header="Name" Width="100" Binding="{Binding Name}"/>
                </DataGrid.Columns>
            </DataGrid>
            <ListBox x:Name="list" Height="100" VerticalAlignment="Bottom">
                <ListBoxItem Content="First"/>
            </ListBox>
        </Grid>
        """;

    private const string Existing = """            <DataGridTextColumn Header="Name" Width="100" Binding="{Binding Name}"/>""" + "\n";

    private readonly string dir = Directory.CreateTempSubdirectory("designer-columns-").FullName;
    private readonly List<(string Method, JsonElement Params)> notifications = [];
    private string file = null!;
    private TestServer server = null!;
    private TestClient client = null!;
    private int documentId;
    private int editor;
    private int nextId = 10;

    public async Task InitializeAsync()
    {
        server = await TestServer.StartAsync();
        client = await server.ConnectAsync();
        await client.InitializeAsync();
        await OpenDocument("View.xaml", View);
    }

    private async Task OpenDocument(string name, string xaml)
    {
        file = Path.Combine(dir, name);
        await File.WriteAllTextAsync(file, xaml.ReplaceLineEndings("\n"));
        documentId = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    // A document whose WPF namespace has a prefix (Phase 16r): what the Columns editor writes takes it, its bindings too.
    private const string PrefixedView = """
        <w:Grid xmlns:w="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <w:DataGrid x:Name="grid" AutoGenerateColumns="False" Height="150" VerticalAlignment="Top">
                <w:DataGrid.Columns>
                    <w:DataGridTextColumn Header="Name" Width="100" Binding="{w:Binding Name}"/>
                </w:DataGrid.Columns>
            </w:DataGrid>
        </w:Grid>
        """;

    private const string PrefixedExisting = """            <w:DataGridTextColumn Header="Name" Width="100" Binding="{w:Binding Name}"/>""" + "\n";

    public static TheoryData<int, string> PrefixedColumnTypes => new()
    {
        { 0, """            <w:DataGridTextColumn Header="Status" Binding="{w:Binding Status}"/>""" + "\n" },
        { 1, """            <w:DataGridCheckBoxColumn Header="Status" Binding="{w:Binding Status}"/>""" + "\n" },
        { 2, """            <w:DataGridComboBoxColumn Header="Status" SelectedItemBinding="{w:Binding Status}" ItemsSource="{x:Null}"/>""" + "\n" },
        { 3, """            <w:DataGridHyperlinkColumn Header="Status" Binding="{w:Binding Status}" ContentBinding="{w:Binding Status}"/>""" + "\n" },
        {
            4,
            """
                        <w:DataGridTemplateColumn Header="Status">
                            <w:DataGridTemplateColumn.CellTemplate>
                                <w:DataTemplate>
                                    <w:TextBlock Text="{w:Binding Status}"/>
                                </w:DataTemplate>
                            </w:DataGridTemplateColumn.CellTemplate>
                        </w:DataGridTemplateColumn>

            """
        },
    };

    // The 16e x 16r gap: a new column's generated {Binding …} is written with the document's prefix for WPF's namespace.
    [Theory]
    [MemberData(nameof(PrefixedColumnTypes))]
    public async Task InAPrefixedDocumentEachColumnTypesBindingsTakeThePrefix(int row, string column)
    {
        await OpenDocument("Prefixed.xaml", PrefixedView);
        await OpenEditor("e1", "Columns");
        await Type("Status");
        await SelectType(row);
        await Click(264, 20); // Add
        Assert.Equal(
            PrefixedView.ReplaceLineEndings("\n").Replace(PrefixedExisting, PrefixedExisting + column.ReplaceLineEndings("\n"), StringComparison.Ordinal),
            await Saved());
    }

    // A prefixed binding is carried through a type change, also into and out of a template column's cell template.
    [Fact]
    public async Task InAPrefixedDocumentATypeChangeKeepsThePrefixedBinding()
    {
        await OpenDocument("Prefixed.xaml", PrefixedView);
        await OpenEditor("e1", "Columns");
        string[] steps =
        [
            """
                        <w:DataGridTemplateColumn Header="Name" Width="100">
                            <w:DataGridTemplateColumn.CellTemplate>
                                <w:DataTemplate>
                                    <w:TextBlock Text="{w:Binding Name}"/>
                                </w:DataTemplate>
                            </w:DataGridTemplateColumn.CellTemplate>
                        </w:DataGridTemplateColumn>

            """,
            """            <w:DataGridTextColumn Header="Name" Width="100" Binding="{w:Binding Name}"/>""" + "\n",
        ];
        int[] types = [4, 0];
        for (int i = 0; i < steps.Length; i++)
        {
            await Click(60, 50); // the column in the list
            await SelectType(types[i]);
            await Click(264, 148); // Change type
            Assert.Equal(
                PrefixedView.ReplaceLineEndings("\n").Replace(PrefixedExisting, steps[i].ReplaceLineEndings("\n"), StringComparison.Ordinal),
                await Saved());
        }
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    // What each of Visual Studio's column types writes (our attributes), after the existing column.
    public static TheoryData<int, string> ColumnTypes => new()
    {
        { 0, """            <DataGridTextColumn Header="Status" Binding="{Binding Status}"/>""" + "\n" },
        { 1, """            <DataGridCheckBoxColumn Header="Status" Binding="{Binding Status}"/>""" + "\n" },
        { 2, """            <DataGridComboBoxColumn Header="Status" SelectedItemBinding="{Binding Status}" ItemsSource="{x:Null}"/>""" + "\n" },
        { 3, """            <DataGridHyperlinkColumn Header="Status" Binding="{Binding Status}" ContentBinding="{Binding Status}"/>""" + "\n" },
        {
            4,
            """
                        <DataGridTemplateColumn Header="Status">
                            <DataGridTemplateColumn.CellTemplate>
                                <DataTemplate>
                                    <TextBlock Text="{Binding Status}"/>
                                </DataTemplate>
                            </DataGridTemplateColumn.CellTemplate>
                        </DataGridTemplateColumn>

            """
        },
    };

    [Theory]
    [MemberData(nameof(ColumnTypes))]
    public async Task EachColumnTypeIsWrittenWithItsOwnBindings(int row, string column)
    {
        await OpenEditor("e1", "Columns");
        await Type("Status");
        await SelectType(row);
        await Click(264, 20); // Add
        Assert.Contains("        <DataGrid.Columns>\n" + Existing + column.ReplaceLineEndings("\n") + "        </DataGrid.Columns>\n", await Saved(), StringComparison.Ordinal);

        // One undo step.
        await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
        Assert.Equal(View.ReplaceLineEndings("\n"), await Saved());
    }

    [Fact]
    public async Task AColumnsTypeChangeKeepsHeaderWidthAndBinding()
    {
        await OpenEditor("e1", "Columns");
        string[] steps =
        [
            // To a check box column: only the tag changes.
            """            <DataGridCheckBoxColumn Header="Name" Width="100" Binding="{Binding Name}"/>""" + "\n",
            // To a combo box column: it has no Binding; the binding is its SelectedItemBinding.
            """            <DataGridComboBoxColumn Header="Name" Width="100" SelectedItemBinding="{Binding Name}"/>""" + "\n",
            // To a template column: the cell template shows the binding.
            """
                        <DataGridTemplateColumn Header="Name" Width="100">
                            <DataGridTemplateColumn.CellTemplate>
                                <DataTemplate>
                                    <TextBlock Text="{Binding Name}"/>
                                </DataTemplate>
                            </DataGridTemplateColumn.CellTemplate>
                        </DataGridTemplateColumn>

            """,
            // Back to a text column: the cell template goes and its binding comes back.
            """            <DataGridTextColumn Header="Name" Width="100" Binding="{Binding Name}"/>""" + "\n",
        ];
        int[] types = [1, 2, 4, 0];
        var texts = new List<string> { await Saved() };
        for (int i = 0; i < steps.Length; i++)
        {
            await Click(60, 50); // the column in the list
            await SelectType(types[i]);
            await Click(264, 148); // Change type
            string text = await Saved();
            Assert.Contains("        <DataGrid.Columns>\n" + steps[i].ReplaceLineEndings("\n") + "        </DataGrid.Columns>\n", text, StringComparison.Ordinal);
            texts.Add(text);
        }

        // Each change is one undo step.
        for (int i = steps.Length - 1; i >= 0; i--)
        {
            await Request("undo", $$$"""{"documentId":{{{documentId}}}}""");
            Assert.Equal(texts[i], await Saved());
        }
    }

    [Fact]
    public async Task AddAnotherItemOffersTheToolboxTypes()
    {
        await OpenEditor("e4", "Items");
        await Type("Press");
        await SelectType(1); // after the container type (ListBoxItem): the toolbox's first control, Button
        await Click(264, 20);
        Assert.Contains("""
                    <ListBoxItem Content="First"/>
                    <Button Content="Press"/>
                </ListBox>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);

        // The container type stays the default: Add with nothing chosen adds a ListBoxItem.
        await Type("Second");
        await Click(264, 20);
        Assert.Contains("""
                    <Button Content="Press"/>
                    <ListBoxItem Content="Second"/>
                </ListBox>
            """.ReplaceLineEndings("\n"), await Saved(), StringComparison.Ordinal);
    }

    private async Task OpenEditor(string componentId, string name)
    {
        JsonElement opened = await Request("property/openEditor", $$$"""{"documentId":{{{documentId}}},"componentIds":["{{{componentId}}}"],"name":"{{{name}}}"}""");
        editor = opened.GetProperty("editorDocumentId").GetInt32();
        Assert.Equal(520, opened.GetProperty("size").GetProperty("width").GetDouble());
        Assert.Equal(200, opened.GetProperty("size").GetProperty("height").GetDouble());
    }

    // Types the text into the editor's text box (8,8 200x24).
    private async Task Type(string text)
    {
        await Click(100, 20);
        foreach (char c in text)
        {
            await Key(c.ToString());
        }
    }

    // Selects the type at a row of the type list: a click on its first row, then the arrow key.
    private async Task SelectType(int row)
    {
        await Click(416, 16);
        for (int i = 0; i < row; i++)
        {
            await Key("ArrowDown");
        }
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

    private async Task Click(double x, double y)
    {
        await Pointer("down", x, y);
        await Pointer("up", x, y);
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
}
