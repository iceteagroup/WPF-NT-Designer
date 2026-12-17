// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace WpfNT.Designer.Serialization.Xaml;

public static partial class XamlLoader
{
    /// <summary>The height of a window's title bar on the surface (Phase 16p).</summary>
    public const double WindowTitleBarHeight = 31;

    /// <summary>The height of a tool window's title bar on the surface.</summary>
    public const double ToolWindowTitleBarHeight = 23;

    /// <summary>The width of a window's border on the surface.</summary>
    public const double WindowBorderThickness = 1;

    private static readonly SolidColorBrush FrameBorder = Frozen(Color.FromRgb(0x8A, 0x8A, 0x8A));
    private static readonly SolidColorBrush TitleBackground = Frozen(Color.FromRgb(0xF3, 0xF3, 0xF3));
    private static readonly SolidColorBrush TitleForeground = Frozen(Color.FromRgb(0x1A, 0x1A, 0x1A));
    private static readonly SolidColorBrush DisabledGlyph = Frozen(Color.FromRgb(0xA0, 0xA0, 0xA0));

    /// <summary>
    /// Gets the client area of a Window document's frame (the element that holds the window's content), or null when
    /// the root is not a window frame.
    /// </summary>
    /// <param name="root">The surface root of a load (<see cref="LoadResult.Root"/>).</param>
    /// <returns>The client area, or null.</returns>
    public static Border? WindowClientArea(FrameworkElement root) =>
        root is Border { Child: DockPanel dock } frame && WindowFrames.TryGetValue(frame, out _) ? dock.Children.OfType<Border>().LastOrDefault() : null;

    /// <summary>Gets the title bar of a Window document's frame, or null (a window with WindowStyle None has none).</summary>
    /// <param name="root">The surface root of a load.</param>
    /// <returns>The title bar, or null.</returns>
    public static FrameworkElement? WindowTitleBar(FrameworkElement root) =>
        root is Border { Child: DockPanel dock } frame && WindowFrames.TryGetValue(frame, out _) && dock.Children.Count == 2 ? (FrameworkElement)dock.Children[0] : null;

    // A Window cannot be a child: the designer draws its frame (Visual Studio does too), built from WPF NT elements.
    // The frame has the window's Width and Height, as a window does at run time (the title bar and border are inside
    // them); the client area below the title bar holds the content with the window's background and resources. The
    // title bar shows Title and Icon and the caption buttons that WindowStyle and ResizeMode give; WindowStyle None
    // has no frame at all. Only the frame stands for the Window in the node map, so its parts are not selectable.
    private static Border WindowFrame(Window window)
    {
        object? content = window.Content;
        window.Content = null;
        UIElement? body = content as UIElement ?? (content is null ? null : new ContentPresenter { Content = content });
        if (window.ResizeMode == ResizeMode.CanResizeWithGrip)
        {
            // The resize grip of the bottom-right corner, over the content.
            var grid = new Grid();
            Plain(grid);
            if (body is not null)
            {
                grid.Children.Add(body);
            }

            Path grip = Glyph("M 9,1 L 1,9 M 9,4 L 4,9 M 9,7 L 7,9", TitleForeground);
            grip.HorizontalAlignment = HorizontalAlignment.Right;
            grip.VerticalAlignment = VerticalAlignment.Bottom;
            grip.Margin = new Thickness(0, 0, 2, 2);
            grip.IsHitTestVisible = false;
            grid.Children.Add(grip);
            body = grid;
        }

        var client = new Border
        {
            Background = window.Background ?? SystemColors.WindowBrush,
            Resources = window.Resources,
            Child = body,
        };
        Plain(client);
        CarryInherited(window, client);

        var dock = new DockPanel { LastChildFill = true };
        Plain(dock);
        bool framed = window.WindowStyle != WindowStyle.None;
        if (framed)
        {
            FrameworkElement title = TitleBar(window);
            DockPanel.SetDock(title, Dock.Top);
            dock.Children.Add(title);
        }

        dock.Children.Add(client);
        var frame = new Border
        {
            Width = window.Width,
            Height = window.Height,
            BorderBrush = FrameBorder,
            BorderThickness = new Thickness(framed ? WindowBorderThickness : 0),
            Background = window.Background ?? SystemColors.WindowBrush,
            Child = dock,
        };
        WindowFrames.AddOrUpdate(frame, true);
        Plain(frame);
        return frame;
    }

    // The inheritable values the window sets (FontSize, Foreground, DataContext, ...): the content is no longer
    // the window's child, so the client area sets them for it, as the window would pass them on at run time. Only values
    // the document or a style gives the window; the theme's defaults stay the content's own.
    private static readonly DependencyProperty[] InheritedByContent =
    [
        TextElement.FontSizeProperty, TextElement.FontFamilyProperty, TextElement.FontStyleProperty, TextElement.FontWeightProperty,
        TextElement.FontStretchProperty, TextElement.ForegroundProperty, FrameworkElement.FlowDirectionProperty,
        FrameworkElement.LanguageProperty, FrameworkElement.DataContextProperty, TextOptions.TextFormattingModeProperty,
        TextOptions.TextRenderingModeProperty, TextOptions.TextHintingModeProperty, UIElement.IsEnabledProperty,
    ];

    private static void CarryInherited(FrameworkElement window, Border client)
    {
        foreach (DependencyProperty property in InheritedByContent)
        {
            if (DependencyPropertyHelper.GetValueSource(window, property).BaseValueSource >= BaseValueSource.Style)
            {
                client.SetValue(property, window.GetValue(property));
            }
        }
    }

    // A Page cannot be a child either: its content in a page area with the page's size, background and
    // resources, without chrome (a page has none of its own). Only the area stands for the Page in the node map.
    private static Border PageFrame(Page page)
    {
        object? content = page.Content;
        page.Content = null;
        UIElement? body = content as UIElement ?? (content is null ? null : new ContentPresenter { Content = content });
        var area = new Border
        {
            Width = page.Width,
            Height = page.Height,
            MinWidth = page.MinWidth,
            MinHeight = page.MinHeight,
            MaxWidth = page.MaxWidth,
            MaxHeight = page.MaxHeight,
            Background = page.Background,
            Resources = page.Resources,
            Child = body,
        };
        Plain(area);
        CarryInherited(page, area);
        return area;
    }

    private static FrameworkElement TitleBar(Window window)
    {
        bool tool = window.WindowStyle == WindowStyle.ToolWindow;
        double height = tool ? ToolWindowTitleBarHeight : WindowTitleBarHeight;
        var bar = new DockPanel { Height = height, Background = TitleBackground, LastChildFill = true };
        Plain(bar);

        // Caption buttons, right to left: close, then maximize and minimize (not on tool windows or NoResize).
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        Plain(buttons);
        DockPanel.SetDock(buttons, Dock.Right);
        double width = tool ? 30 : 46;
        if (!tool && window.ResizeMode != ResizeMode.NoResize)
        {
            buttons.Children.Add(CaptionButton("M 0,5 L 10,5", width, height, TitleForeground));
            buttons.Children.Add(CaptionButton("M 0.5,0.5 L 9.5,0.5 L 9.5,9.5 L 0.5,9.5 Z", width, height,
                window.ResizeMode == ResizeMode.CanMinimize ? DisabledGlyph : TitleForeground));
        }

        buttons.Children.Add(CaptionButton("M 0,0 L 10,10 M 10,0 L 0,10", width, height, TitleForeground));
        bar.Children.Add(buttons);

        if (!tool && window.Icon is { } icon)
        {
            var image = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Plain(image);
            DockPanel.SetDock(image, Dock.Left);
            bar.Children.Add(image);
        }

        var title = new TextBlock
        {
            Text = window.Title ?? string.Empty,
            Foreground = TitleForeground,
            FontSize = tool ? 11 : 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Plain(title);
        bar.Children.Add(title);
        return bar;
    }

    private static Border CaptionButton(string data, double width, double height, Brush stroke)
    {
        var button = new Border { Width = width, Height = height, Background = Brushes.Transparent, Child = Glyph(data, stroke) };
        Plain(button);
        return button;
    }

    private static Path Glyph(string data, Brush stroke)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data),
            Stroke = stroke,
            StrokeThickness = 1,
            Width = 10,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Plain(path);
        return path;
    }

    // The frame's parts keep their own look: an implicit style of the application (a TextBlock style in App.xaml) does
    // not restyle the title bar.
    private static void Plain(FrameworkElement element) => element.Style = new Style(element.GetType());

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // The roots that are loader-made window frames: kept aside, not in the frame's Tag, which the property grid shows as
    // the window's own (a local Tag the XAML never set).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, object> WindowFrames = new();
}
