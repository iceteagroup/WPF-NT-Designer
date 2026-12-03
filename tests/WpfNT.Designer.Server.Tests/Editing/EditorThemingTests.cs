// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>The colours of an editor surface's theme: what the client sends, checked and completed.</summary>
public sealed class EditorThemingTests
{
    [Theory]
    [InlineData("#12345g")]
    [InlineData("red")]
    [InlineData("#fff")]
    [InlineData("#1234567")]
    [InlineData("123456")]
    [InlineData("#-12345")]
    [InlineData("")]
    [InlineData(null)]
    public void OnlySixDigitHexColoursParse(string? text) => Assert.Null(EditorTheming.Parse(text));

    [Fact]
    public void ASixDigitHexColourParses()
    {
        System.Windows.Media.Color? color = EditorTheming.Parse("#0A50fF");
        Assert.NotNull(color);
        Assert.Equal((0x0a, 0x50, 0xff), (color.Value.R, color.Value.G, color.Value.B));
    }

    [Fact]
    public void NoThemeIsLight()
    {
        Assert.Equal(EditorTheming.Resolve(new EditorTheme { Kind = ThemeKind.Light }), EditorTheming.Resolve(null));
        Assert.Equal("#f5f5f5", EditorTheming.Resolve(null).Background);
    }

    [Fact]
    public void ColoursThatDoNotParseTakeTheKindsDefaults()
    {
        EditorTheming.Palette dark = EditorTheming.Resolve(new EditorTheme { Kind = ThemeKind.Dark });
        EditorTheming.Palette bad = EditorTheming.Resolve(new EditorTheme
        {
            Kind = ThemeKind.Dark,
            Background = "#12345g",
            Foreground = "red",
            ControlBackground = "#fff",
            Border = string.Empty,
            SelectionBackground = null,
            Accent = "#4DAAFC",
            Hover = "#1E1E1E",
        });
        Assert.Equal(dark with { Hover = "#1e1e1e" }, bad);
        Assert.Equal("#2b2b2b", bad.Background);
        Assert.Equal("#f1f1f1", bad.Foreground);
    }

    [Fact]
    public void HighContrastKeepsHoverSelectionAndInactiveSelectionApart()
    {
        EditorTheming.Palette p = EditorTheming.Resolve(new EditorTheme { Kind = ThemeKind.HighContrast });
        Assert.NotEqual(p.Hover, p.SelectionBackground);
        Assert.NotEqual(p.Hover, p.Background);
        Assert.Equal(p.SelectionBackground, p.InactiveSelectionBackground);

        // Elsewhere a selection without the focus takes the border colour, with the ordinary text.
        EditorTheming.Palette light = EditorTheming.Resolve(new EditorTheme { Kind = ThemeKind.Light, Border = "#aabbcc" });
        Assert.Equal(("#aabbcc", light.Foreground), (light.InactiveSelectionBackground, light.InactiveSelectionForeground));
    }

    [Fact]
    public void OnlyTheDesignersOwnEditorsFollowTheTheme()
    {
        Assert.True(EditorTheming.Themes(typeof(WpfNT.Designer.Design.TextCategoryEditor)));
        Assert.True(EditorTheming.Themes(typeof(WpfNT.Designer.Design.ItemsCollectionEditor)));
        Assert.False(EditorTheming.Themes(typeof(EditorThemingTests)));
        Assert.False(EditorTheming.Themes(null));
    }
}
