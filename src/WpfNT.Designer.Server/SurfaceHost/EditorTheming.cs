// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// Draws an editor surface in the designer's theme (property, category, extended and dialog editors): its background
/// and text, and the system colours and controls an editor is made of. The system colour keys (window, control, text,
/// highlight, gray text, info) are redefined in the editor's resources, so editors of design assemblies that use them
/// follow too; text boxes, lists and buttons get implicit styles, buttons and list items a plain template of their own
/// (the theme's templates draw their hover, pressed and selected states in fixed light colours). Applying again
/// replaces the resources, so an open editor changes colours and keeps its state.
/// </summary>
internal static class EditorTheming
{
    /// <summary>The colours of one theme, <c>#rrggbb</c>.</summary>
    internal sealed record Palette(
        string Background,
        string Foreground,
        string ControlBackground,
        string Border,
        string SelectionBackground,
        string SelectionForeground,
        string Muted,
        string Hover,
        string Accent,
        string InactiveSelectionBackground,
        string InactiveSelectionForeground,
        string Primary,
        string PrimaryForeground,
        string PrimaryBorder);

    // The client's own tokens of each theme (shared/web-client/styles.css): the editor's background is the panel's.
    // The accent is the client's link colour; a selection in a list without the focus takes the border colour (in high
    // contrast it stays the selection). High contrast's hover is a dark grey, distinct from the selection.
    private static readonly Palette Light = new("#f5f5f5", "#1e1e1e", "#ffffff", "#cccedb", "#cce4f7", "#1e1e1e", "#6d6d6d", "#e5f1fb", "#0b62c4", "#cccedb", "#1e1e1e", "#005fb8", "#ffffff", "#005fb8");
    private static readonly Palette Dark = new("#2b2b2b", "#f1f1f1", "#333337", "#3f3f46", "#094771", "#ffffff", "#a8a8a8", "#3e3e40", "#4daafc", "#3f3f46", "#f1f1f1", "#0078d4", "#ffffff", "#0078d4");
    private static readonly Palette HighContrast = new("#000000", "#ffffff", "#000000", "#ffffff", "#1aebff", "#000000", "#3ff23f", "#303030", "#ffff00", "#1aebff", "#000000", "#000000", "#ffffff", "#ffffff");

    // The designer's own editors (WpfNT.Designer.Design) follow the theme; third-party editors stay light.
    private static readonly System.Reflection.Assembly BuiltIn = typeof(WpfNT.Designer.Design.TextCategoryEditor).Assembly;

    /// <summary>Gets whether an editor from this provider (its editor type) follows the designer's theme: the designer's own.</summary>
    public static bool Themes(Type? provider) => provider?.Assembly == BuiltIn;

    /// <summary>Gets the colours of a theme: its own, each missing or invalid one from the kind's defaults (no theme: light).</summary>
    public static Palette Resolve(EditorTheme? theme)
    {
        Palette defaults = theme?.Kind switch
        {
            ThemeKind.Dark => Dark,
            ThemeKind.HighContrast => HighContrast,
            _ => Light,
        };
        if (theme is null)
        {
            return defaults;
        }

        static string Pick(string? value, string fallback) => Parse(value) is not null ? value!.ToLowerInvariant() : fallback;
        string border = Pick(theme.Border, defaults.Border);
        string foreground = Pick(theme.Foreground, defaults.Foreground);
        string selection = Pick(theme.SelectionBackground, defaults.SelectionBackground);
        string selectionText = Pick(theme.SelectionForeground, defaults.SelectionForeground);
        bool highContrast = theme.Kind == ThemeKind.HighContrast;
        return new Palette(
            Pick(theme.Background, defaults.Background),
            foreground,
            Pick(theme.ControlBackground, defaults.ControlBackground),
            border,
            selection,
            selectionText,
            Pick(theme.Muted, defaults.Muted),
            Pick(theme.Hover, defaults.Hover),
            Pick(theme.Accent, defaults.Accent),
            highContrast ? selection : border,
            highContrast ? selectionText : foreground,
            defaults.Primary,
            defaults.PrimaryForeground,
            defaults.PrimaryBorder);
    }

    /// <summary>
    /// Draws the editor's content in a theme's colours (again, when the theme changes). A third-party editor
    /// (<paramref name="themed"/> false) stays on the light, white surface with WPF NT's own colours it was written for:
    /// its local backgrounds and inherited text keep their contrast in any theme.
    /// </summary>
    public static void Apply(Border content, EditorTheme? theme, bool themed = true)
    {
        if (!themed)
        {
            content.Background = Brushes.White;
            content.ClearValue(TextElement.ForegroundProperty);
            content.Resources = new ResourceDictionary();
            return;
        }

        Palette p = Resolve(theme);
        content.Background = Brush(p.Background);
        TextElement.SetForeground(content, Brush(p.Foreground));
        content.Resources = Resources(p);
    }

    /// <summary>A <c>#rrggbb</c> colour, or null.</summary>
    internal static Color? Parse(string? text)
    {
        if (text is not { Length: 7 } || text[0] != '#'
            || !uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
        {
            return null;
        }

        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private static SolidColorBrush Brush(string color)
    {
        var brush = new SolidColorBrush(Parse(color)!.Value);
        brush.Freeze();
        return brush;
    }

    private static ResourceDictionary Resources(Palette p)
    {
        var resources = new ResourceDictionary
        {
            [SystemColors.WindowBrushKey] = Brush(p.ControlBackground),
            [SystemColors.WindowTextBrushKey] = Brush(p.Foreground),
            [SystemColors.ControlBrushKey] = Brush(p.Background),
            [SystemColors.ControlTextBrushKey] = Brush(p.Foreground),
            [SystemColors.ControlLightBrushKey] = Brush(p.ControlBackground),
            [SystemColors.ControlLightLightBrushKey] = Brush(p.ControlBackground),
            [SystemColors.ControlDarkBrushKey] = Brush(p.Border),
            [SystemColors.ControlDarkDarkBrushKey] = Brush(p.Border),
            [SystemColors.ActiveBorderBrushKey] = Brush(p.Border),
            [SystemColors.HighlightBrushKey] = Brush(p.SelectionBackground),
            [SystemColors.HighlightTextBrushKey] = Brush(p.SelectionForeground),
            [SystemColors.InactiveSelectionHighlightBrushKey] = Brush(p.InactiveSelectionBackground),
            [SystemColors.InactiveSelectionHighlightTextBrushKey] = Brush(p.InactiveSelectionForeground),
            [SystemColors.HotTrackBrushKey] = Brush(p.Accent),
            [SystemColors.GrayTextBrushKey] = Brush(p.Muted),
            [SystemColors.InfoBrushKey] = Brush(p.ControlBackground),
            [SystemColors.InfoTextBrushKey] = Brush(p.Foreground),
            [SystemColors.MenuBrushKey] = Brush(p.ControlBackground),
            [SystemColors.MenuTextBrushKey] = Brush(p.Foreground),
            [SystemColors.WindowColorKey] = Parse(p.ControlBackground)!.Value,
            [SystemColors.ControlTextColorKey] = Parse(p.Foreground)!.Value,
            [SystemColors.HighlightColorKey] = Parse(p.SelectionBackground)!.Value,
            [SystemColors.HighlightTextColorKey] = Parse(p.SelectionForeground)!.Value,
        };
        resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles(p)));
        return resources;
    }

    // Implicit styles of the controls editors are made of. Text boxes and lists keep the theme's templates (they draw
    // their background, border and text from these properties); buttons and list items get plain templates whose
    // hover, pressed, checked, selected and disabled states use the theme's colours. The EditorDialog styles are the
    // rounded ones the collection editors ask for by key.
    private static string Styles(Palette p) => $$"""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:sys="clr-namespace:System;assembly=System.Runtime">
            <Style x:Key="EditorTextInput" TargetType="Control">
                <Setter Property="Background" Value="{{p.ControlBackground}}"/>
                <Setter Property="Foreground" Value="{{p.Foreground}}"/>
                <Setter Property="BorderBrush" Value="{{p.Border}}"/>
            </Style>
            <Style TargetType="TextBox" BasedOn="{StaticResource EditorTextInput}">
                <Setter Property="CaretBrush" Value="{{p.Foreground}}"/>
                <Setter Property="SelectionBrush" Value="{{p.SelectionBackground}}"/>
            </Style>
            <Style TargetType="PasswordBox" BasedOn="{StaticResource EditorTextInput}">
                <Setter Property="CaretBrush" Value="{{p.Foreground}}"/>
                <Setter Property="SelectionBrush" Value="{{p.SelectionBackground}}"/>
            </Style>
            <Style TargetType="ListBox" BasedOn="{StaticResource EditorTextInput}"/>
            <Style TargetType="ListView" BasedOn="{StaticResource EditorTextInput}"/>
            <Style TargetType="TreeView" BasedOn="{StaticResource EditorTextInput}"/>
            <Style TargetType="ComboBox">
                <Setter Property="Foreground" Value="{{p.Foreground}}"/>
                <Setter Property="BorderBrush" Value="{{p.Border}}"/>
            </Style>
            <Style TargetType="CheckBox">
                <Setter Property="Foreground" Value="{{p.Foreground}}"/>
            </Style>
            <Style TargetType="RadioButton">
                <Setter Property="Foreground" Value="{{p.Foreground}}"/>
            </Style>
            <Style TargetType="Label">
                <Setter Property="Foreground" Value="{{p.Foreground}}"/>
            </Style>
            <!-- The theme's scroll bar has light arrows and a light thumb of its own: this one is a rounded thumb only. -->
            <Style x:Key="EditorScrollPage" TargetType="RepeatButton">
                <Setter Property="Focusable" Value="False"/>
                <Setter Property="IsTabStop" Value="False"/>
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="RepeatButton">
                            <Border Background="Transparent"/>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
            <Style x:Key="EditorScrollThumb" TargetType="Thumb">
                <Setter Property="IsTabStop" Value="False"/>
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="Thumb">
                            <Border x:Name="Grip" Margin="2" CornerRadius="4" Background="{TemplateBinding Background}" Opacity="0.6"/>
                            <ControlTemplate.Triggers>
                                <Trigger Property="IsMouseOver" Value="True">
                                    <Setter TargetName="Grip" Property="Opacity" Value="0.8"/>
                                </Trigger>
                                <Trigger Property="IsDragging" Value="True">
                                    <Setter TargetName="Grip" Property="Opacity" Value="1"/>
                                </Trigger>
                            </ControlTemplate.Triggers>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
            <Style TargetType="ScrollBar">
                <Setter Property="Background" Value="{{p.ControlBackground}}"/>
                <Setter Property="BorderBrush" Value="{{p.ControlBackground}}"/>
                <Setter Property="Foreground" Value="{{p.Muted}}"/>
                <Setter Property="Width" Value="12"/>
                <Setter Property="MinWidth" Value="0"/>
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="ScrollBar">
                            <Border Background="{TemplateBinding Background}" SnapsToDevicePixels="True">
                                <Track x:Name="PART_Track" IsDirectionReversed="True">
                                    <!-- A thumb is at least half this long: a long list keeps one that can be caught. -->
                                    <Track.Resources>
                                        <sys:Double x:Key="{x:Static SystemParameters.VerticalScrollBarButtonHeightKey}">40</sys:Double>
                                    </Track.Resources>
                                    <Track.DecreaseRepeatButton>
                                        <RepeatButton Style="{StaticResource EditorScrollPage}" Command="ScrollBar.PageUpCommand"/>
                                    </Track.DecreaseRepeatButton>
                                    <Track.IncreaseRepeatButton>
                                        <RepeatButton Style="{StaticResource EditorScrollPage}" Command="ScrollBar.PageDownCommand"/>
                                    </Track.IncreaseRepeatButton>
                                    <Track.Thumb>
                                        <Thumb Style="{StaticResource EditorScrollThumb}" Background="{TemplateBinding Foreground}"/>
                                    </Track.Thumb>
                                </Track>
                            </Border>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
                <Style.Triggers>
                    <Trigger Property="Orientation" Value="Horizontal">
                        <Setter Property="Width" Value="Auto"/>
                        <Setter Property="Height" Value="12"/>
                        <Setter Property="MinHeight" Value="0"/>
                        <Setter Property="Template">
                            <Setter.Value>
                        <ControlTemplate TargetType="ScrollBar">
                            <Border Background="{TemplateBinding Background}" SnapsToDevicePixels="True">
                                <Track x:Name="PART_Track">
                                    <!-- A thumb is at least half this long: a long list keeps one that can be caught. -->
                                    <Track.Resources>
                                        <sys:Double x:Key="{x:Static SystemParameters.HorizontalScrollBarButtonWidthKey}">40</sys:Double>
                                    </Track.Resources>
                                    <Track.DecreaseRepeatButton>
                                        <RepeatButton Style="{StaticResource EditorScrollPage}" Command="ScrollBar.PageLeftCommand"/>
                                    </Track.DecreaseRepeatButton>
                                    <Track.IncreaseRepeatButton>
                                        <RepeatButton Style="{StaticResource EditorScrollPage}" Command="ScrollBar.PageRightCommand"/>
                                    </Track.IncreaseRepeatButton>
                                    <Track.Thumb>
                                        <Thumb Style="{StaticResource EditorScrollThumb}" Background="{TemplateBinding Foreground}"/>
                                    </Track.Thumb>
                                </Track>
                            </Border>
                        </ControlTemplate>
                            </Setter.Value>
                        </Setter>
                    </Trigger>
                </Style.Triggers>
            </Style>
            <Style TargetType="ToolTip">
                <Setter Property="Background" Value="{{p.ControlBackground}}"/>
                <Setter Property="Foreground" Value="{{p.Foreground}}"/>
                <Setter Property="BorderBrush" Value="{{p.Border}}"/>
            </Style>
            <Style x:Key="EditorButton" TargetType="ButtonBase">
                <Setter Property="Background" Value="{{p.ControlBackground}}"/>
                <Setter Property="Foreground" Value="{{p.Foreground}}"/>
                <Setter Property="BorderBrush" Value="{{p.Border}}"/>
                <Setter Property="BorderThickness" Value="1"/>
                <Setter Property="Padding" Value="1"/>
                <Setter Property="HorizontalContentAlignment" Value="Center"/>
                <Setter Property="VerticalContentAlignment" Value="Center"/>
                <Setter Property="Template">
                    <Setter.Value>
                        {{ButtonTemplate(p, 0)}}
                    </Setter.Value>
                </Setter>
            </Style>
            <Style TargetType="Button" BasedOn="{StaticResource EditorButton}">
                <Style.Triggers>
                    <Trigger Property="IsDefaulted" Value="True">
                        <Setter Property="BorderBrush" Value="{{p.Accent}}"/>
                    </Trigger>
                </Style.Triggers>
            </Style>
            <Style x:Key="EditorDialogButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button} }">
                <Setter Property="Template">
                    <Setter.Value>
                        {{ButtonTemplate(p, 4)}}
                    </Setter.Value>
                </Setter>
            </Style>
            <Style x:Key="EditorDialogPrimaryButton" TargetType="Button" BasedOn="{StaticResource EditorDialogButton}">
                <Setter Property="Background" Value="{{p.Primary}}"/>
                <Setter Property="Foreground" Value="{{p.PrimaryForeground}}"/>
                <Setter Property="BorderBrush" Value="{{p.PrimaryBorder}}"/>
            </Style>
            <Style x:Key="EditorDialogTextBox" TargetType="TextBox" BasedOn="{StaticResource {x:Type TextBox} }">
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="TextBox">
                            <Border x:Name="Chrome" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                                    BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="4" SnapsToDevicePixels="True">
                                <ScrollViewer x:Name="PART_ContentHost" Margin="2,0" Focusable="False" VerticalAlignment="Center"
                                              HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Hidden"/>
                            </Border>
                            <ControlTemplate.Triggers>
                                <Trigger Property="IsKeyboardFocused" Value="True">
                                    <Setter TargetName="Chrome" Property="BorderBrush" Value="{{p.Accent}}"/>
                                </Trigger>
                                <Trigger Property="IsEnabled" Value="False">
                                    <Setter Property="Foreground" Value="{{p.Muted}}"/>
                                </Trigger>
                            </ControlTemplate.Triggers>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
            <Style x:Key="EditorDialogListBox" TargetType="ListBox" BasedOn="{StaticResource {x:Type ListBox} }">
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="ListBox">
                            <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                                    BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="4" Padding="1" SnapsToDevicePixels="True">
                                <ScrollViewer Focusable="False">
                                    <ItemsPresenter SnapsToDevicePixels="{TemplateBinding SnapsToDevicePixels}"/>
                                </ScrollViewer>
                            </Border>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
            <Style TargetType="RepeatButton" BasedOn="{StaticResource EditorButton}"/>
            <Style TargetType="ToggleButton" BasedOn="{StaticResource EditorButton}">
                <Style.Triggers>
                    <Trigger Property="IsChecked" Value="True">
                        <Setter Property="Background" Value="{{p.SelectionBackground}}"/>
                        <Setter Property="Foreground" Value="{{p.SelectionForeground}}"/>
                    </Trigger>
                </Style.Triggers>
            </Style>
            <Style TargetType="ListBoxItem">
                <Setter Property="Foreground" Value="{{p.Foreground}}"/>
                <Setter Property="Template">
                    <Setter.Value>
                        <ControlTemplate TargetType="ListBoxItem">
                            <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                                    BorderThickness="{TemplateBinding BorderThickness}" Padding="{TemplateBinding Padding}" SnapsToDevicePixels="True">
                                <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                                  VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
                            </Border>
                            <ControlTemplate.Triggers>
                                <Trigger Property="IsMouseOver" Value="True">
                                    <Setter TargetName="Bd" Property="Background" Value="{{p.Hover}}"/>
                                </Trigger>
                                <Trigger Property="IsSelected" Value="True">
                                    <Setter TargetName="Bd" Property="Background" Value="{{p.SelectionBackground}}"/>
                                    <Setter Property="Foreground" Value="{{p.SelectionForeground}}"/>
                                </Trigger>
                                <MultiTrigger>
                                    <MultiTrigger.Conditions>
                                        <Condition Property="IsSelected" Value="True"/>
                                        <Condition Property="Selector.IsSelectionActive" Value="False"/>
                                    </MultiTrigger.Conditions>
                                    <Setter TargetName="Bd" Property="Background" Value="{{p.InactiveSelectionBackground}}"/>
                                    <Setter Property="Foreground" Value="{{p.InactiveSelectionForeground}}"/>
                                </MultiTrigger>
                                <Trigger Property="IsKeyboardFocused" Value="True">
                                    <Setter TargetName="Bd" Property="BorderBrush" Value="{{p.Accent}}"/>
                                </Trigger>
                                <Trigger Property="IsEnabled" Value="False">
                                    <Setter Property="Foreground" Value="{{p.Muted}}"/>
                                </Trigger>
                            </ControlTemplate.Triggers>
                        </ControlTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
        </ResourceDictionary>
        """;

    // A button's template: a border with the corners' radius around the content.
    private static string ButtonTemplate(Palette p, int radius) => $$"""
        <ControlTemplate TargetType="ButtonBase">
            <Border x:Name="Chrome" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                    BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="{{radius}}" SnapsToDevicePixels="True">
                <ContentPresenter Margin="{TemplateBinding Padding}" RecognizesAccessKey="True" Focusable="False"
                                  HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                  VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
            </Border>
            <ControlTemplate.Triggers>
                <!-- What the pointer is over is outlined in the accent: its background stays, so a set
                     toggle or the current choice (the selection colour) still shows. -->
                <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="Chrome" Property="BorderBrush" Value="{{p.Accent}}"/>
                </Trigger>
                <Trigger Property="IsKeyboardFocused" Value="True">
                    <Setter TargetName="Chrome" Property="BorderBrush" Value="{{p.Accent}}"/>
                    <Setter TargetName="Chrome" Property="BorderThickness" Value="2"/>
                </Trigger>
                <Trigger Property="IsPressed" Value="True">
                    <Setter TargetName="Chrome" Property="Background" Value="{{p.SelectionBackground}}"/>
                    <Setter Property="Foreground" Value="{{p.SelectionForeground}}"/>
                </Trigger>
                <Trigger Property="IsEnabled" Value="False">
                    <Setter Property="Foreground" Value="{{p.Muted}}"/>
                </Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>
        """;
}
