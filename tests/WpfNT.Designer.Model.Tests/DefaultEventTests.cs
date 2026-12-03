// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;

namespace WpfNT.Designer.Model.Tests;

/// <summary>
/// Phase 16l: the event a double-click on an element creates a handler for, from <c>[DefaultEvent]</c>.
/// WPF NT's attributes that name no event (CheckBox's <c>CheckStateChanged</c>, ItemsControl's <c>OnItemsChanged</c>,
/// TabItem's <c>IsSelectedChanged</c>) are skipped for the next base type's; without one, the root gets <c>Loaded</c>
/// and other elements none.
/// </summary>
public sealed class DefaultEventTests
{
    [Theory]
    [InlineData(typeof(Button), "Click")]
    [InlineData(typeof(RepeatButton), "Click")]
    [InlineData(typeof(MenuItem), "Click")]
    [InlineData(typeof(ToggleButton), "Checked")]
    [InlineData(typeof(CheckBox), "Checked")]
    [InlineData(typeof(RadioButton), "Checked")]
    [InlineData(typeof(ComboBox), "SelectionChanged")]
    [InlineData(typeof(ListBox), "SelectionChanged")]
    [InlineData(typeof(TabControl), "SelectionChanged")]
    [InlineData(typeof(ListBoxItem), "Selected")]
    [InlineData(typeof(Slider), "ValueChanged")]
    [InlineData(typeof(ScrollBar), "ValueChanged")]
    [InlineData(typeof(ProgressBar), "ValueChanged")]
    [InlineData(typeof(ScrollViewer), "ScrollChanged")]
    [InlineData(typeof(Thumb), "DragDelta")]
    [InlineData(typeof(ContextMenu), "Opened")]
    [InlineData(typeof(ToolTip), "Opened")]
    // no [DefaultEvent] in WPF, but one is usual.
    [InlineData(typeof(TextBox), "TextChanged")]
    [InlineData(typeof(RichTextBox), "TextChanged")]
    [InlineData(typeof(PasswordBox), "PasswordChanged")]
    [InlineData(typeof(TreeView), "SelectedItemChanged")]
    [InlineData(typeof(DatePicker), "SelectedDateChanged")]
    public void TheDefaultEventOfEachBuiltInType(Type type, string expected)
    {
        Assert.Equal(expected, DesignCommands.DefaultEvent(type));
        Assert.NotNull(type.GetEvent(expected));
    }

    [Theory]
    [InlineData(typeof(UserControl))]
    [InlineData(typeof(Window))]
    [InlineData(typeof(Page))]
    [InlineData(typeof(Grid))]
    public void TheRootGetsLoaded(Type type)
    {
        Assert.Equal("Loaded", DesignCommands.DefaultEvent(type, isRoot: true));
    }

    [Theory]
    [InlineData(typeof(TabItem))]
    [InlineData(typeof(ItemsControl))]
    [InlineData(typeof(TextBlock))]
    [InlineData(typeof(Label))]
    [InlineData(typeof(Grid))]
    [InlineData(typeof(Canvas))]
    [InlineData(typeof(Border))]
    [InlineData(typeof(Rectangle))]
    [InlineData(typeof(UserControl))]
    public void AnElementWithoutADefaultEventGetsNoneBelowTheRoot(Type type)
    {
        Assert.Null(DesignCommands.DefaultEvent(type));
    }

    [Fact]
    public void ATypeWithoutEventsHasNone()
    {
        Assert.Null(DesignCommands.DefaultEvent(typeof(System.Windows.Media.SolidColorBrush)));
    }
}
