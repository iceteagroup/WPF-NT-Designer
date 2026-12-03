// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows.Controls;
using WpfNT.Designer.Design;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model.Tests;

/// <summary>
/// Phase 16e: <see cref="ModelItem.ChangeType"/> renames an element in place, with the new type's prefix, and removes
/// only what the new type cannot take; the DataGrid columns editor keeps a column's binding (also written as a property
/// element) and drops cell styles that do not fit the new cells.
/// </summary>
public sealed class ChangeTypeTests
{
    private static readonly string Local = $"clr-namespace:{typeof(TestBadge).Namespace};assembly={typeof(TestBadge).Assembly.GetName().Name}";

    private static string Root(string content) => $$"""
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                xmlns:local="{{Local}}"
                mc:Ignorable="d">
        {{content}}
        </Canvas>
        """.ReplaceLineEndings("\n");

    private static (XamlModelService Model, List<ModelCommit> Commits) Create(string text)
    {
        var model = new XamlModelService(XamlDocument.Parse(text), new EditingContext());
        var commits = new List<ModelCommit>();
        model.Committed += commits.Add;
        return (model, commits);
    }

    private static ModelItem Find(XamlModelService model, string localName) =>
        model.ItemFor(model.Document.Elements.First(e => e.LocalName == localName));

    [Fact]
    public void APrefixedCustomTypeBecomesABuiltInType()
    {
        (XamlModelService model, List<ModelCommit> commits) = Create(Root("""
                <local:TestBadge x:Name="badge" Canvas.Left="5" d:IsLocked="True" Width="40" IsTabStop="False">
                    <local:TestBadge.Background>
                        <SolidColorBrush Color="Red"/>
                    </local:TestBadge.Background>
                    <local:TestBadge.Template>
                        <ControlTemplate/>
                    </local:TestBadge.Template>
                    <Control.Foreground>
                        <SolidColorBrush Color="Blue"/>
                    </Control.Foreground>
                    <FrameworkElement.Tag>
                        <SolidColorBrush Color="Green"/>
                    </FrameworkElement.Tag>
                    <Canvas.Top>
                        <x:Double>7</x:Double>
                    </Canvas.Top>
                </local:TestBadge>
            """));
        ModelItem badge = Find(model, "TestBadge");
        badge.ChangeType(typeof(Border));

        // The tag and the element's own property elements get Border's (unprefixed) name; IsTabStop, the Template and the
        // Control-qualified Foreground (a Border is not a Control) go; x:Name, the attached Canvas.Left and Canvas.Top,
        // d:IsLocked, Width and the FrameworkElement-qualified Tag stay.
        Assert.Equal(Root("""
                <Border x:Name="badge" Canvas.Left="5" d:IsLocked="True" Width="40">
                    <Border.Background>
                        <SolidColorBrush Color="Red"/>
                    </Border.Background>
                    <FrameworkElement.Tag>
                        <SolidColorBrush Color="Green"/>
                    </FrameworkElement.Tag>
                    <Canvas.Top>
                        <x:Double>7</x:Double>
                    </Canvas.Top>
                </Border>
            """), model.Document.Text);
        Assert.Equal(typeof(Border), badge.ItemType);
        Assert.Single(commits);
    }

    private static string Grid(string columns) => Root($$"""
                <DataGrid>
                    <DataGrid.Columns>
            {{columns}}
                    </DataGrid.Columns>
                </DataGrid>
            """);

    private static string Change(string columns, Type type)
    {
        (XamlModelService model, List<ModelCommit> commits) = Create(Grid(columns));
        ModelItem column = model.ItemFor(model.Document.Elements.First(e => e.LocalName.StartsWith("DataGrid", StringComparison.Ordinal) && e.LocalName.EndsWith("Column", StringComparison.Ordinal)));
        using (ModelEditingScope scope = column.BeginEdit("Change column type"))
        {
            DataGridColumnsEditor.ChangeType(column, type);
            scope.Complete();
        }

        Assert.Single(commits); // one undo step
        return model.Document.Text;
    }

    [Fact]
    public void NameDesignTimeAndAttachedAttributesSurviveAColumnTypeChange()
    {
        Assert.Equal(
            Grid("""
                        <DataGridCheckBoxColumn x:Name="done" d:IsHidden="True" Grid.Row="1" Header="Done" Width="50" Binding="{Binding Done}"/>
            """),
            Change("""
                        <DataGridTextColumn x:Name="done" d:IsHidden="True" Grid.Row="1" Header="Done" Width="50" Binding="{Binding Done}" FontWeight="Bold"/>
            """, typeof(DataGridCheckBoxColumn)));
    }

    [Fact]
    public void CellStylesGoWhenTheCellsAreOtherElements()
    {
        const string Text = """
                        <DataGridTextColumn Header="Name" Binding="{Binding Name}" ElementStyle="{StaticResource Cell}">
                            <DataGridBoundColumn.EditingElementStyle>
                                <Style TargetType="TextBox"/>
                            </DataGridBoundColumn.EditingElementStyle>
                        </DataGridTextColumn>
            """;

        // A CheckBox column's cells are CheckBoxes: the TextBlock and TextBox styles go.
        Assert.Equal(
            Grid("""
                        <DataGridCheckBoxColumn Header="Name" Binding="{Binding Name}"/>
            """),
            Change(Text, typeof(DataGridCheckBoxColumn)));

        // A hyperlink column shows a TextBlock and edits in a TextBox, as a text column: both stay.
        Assert.Equal(Grid(Text.Replace("DataGridTextColumn", "DataGridHyperlinkColumn", StringComparison.Ordinal)), Change(Text, typeof(DataGridHyperlinkColumn)));
    }

    private const string ElementBinding = """
                        <DataGridTextColumn Header="Name">
                            <DataGridTextColumn.Binding>
                                <Binding Path="Name" Mode="OneWay"/>
                            </DataGridTextColumn.Binding>
                        </DataGridTextColumn>
            """;

    [Fact]
    public void ABindingWrittenAsAPropertyElementIsCarried()
    {
        // To a check box column: the property element is renamed with the column.
        Assert.Equal(Grid(ElementBinding.Replace("DataGridTextColumn", "DataGridCheckBoxColumn", StringComparison.Ordinal)), Change(ElementBinding, typeof(DataGridCheckBoxColumn)));

        // A base-qualified Binding stays as written, and no attribute is added beside it.
        string based = ElementBinding.Replace("DataGridTextColumn.Binding", "DataGridBoundColumn.Binding", StringComparison.Ordinal);
        Assert.Equal(Grid(based.Replace("DataGridTextColumn", "DataGridCheckBoxColumn", StringComparison.Ordinal)), Change(based, typeof(DataGridCheckBoxColumn)));

        // A combo box column has no Binding: the element becomes its SelectedItemBinding.
        Assert.Equal(
            Grid("""
                        <DataGridComboBoxColumn Header="Name">
                            <DataGridComboBoxColumn.SelectedItemBinding>
                                <Binding Path="Name" Mode="OneWay"/>
                            </DataGridComboBoxColumn.SelectedItemBinding>
                        </DataGridComboBoxColumn>
            """),
            Change(ElementBinding, typeof(DataGridComboBoxColumn)));

        // A template column shows it in its cell template's TextBlock, and gives it back to a text column.
        const string Template = """
                        <DataGridTemplateColumn Header="Name">
                            <DataGridTemplateColumn.CellTemplate>
                                <DataTemplate>
                                    <TextBlock>
                                        <TextBlock.Text>
                                            <Binding Path="Name" Mode="OneWay"/>
                                        </TextBlock.Text>
                                    </TextBlock>
                                </DataTemplate>
                            </DataGridTemplateColumn.CellTemplate>
                        </DataGridTemplateColumn>
            """;
        Assert.Equal(Grid(Template), Change(ElementBinding, typeof(DataGridTemplateColumn)));
        Assert.Equal(Grid(ElementBinding), Change(Template, typeof(DataGridTextColumn)));
    }
}
