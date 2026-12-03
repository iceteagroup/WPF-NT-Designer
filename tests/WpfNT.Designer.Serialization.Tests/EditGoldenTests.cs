// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Serialization.Tests;

/// <summary>
/// Phase 4 done-when: each edit type produces a minimal diff. Every case applies one edit to a corpus file and
/// compares the whole result with a golden file (Golden/Edits/&lt;case&gt;.xaml; WPFNT_UPDATE_GOLDEN=1 rewrites them,
/// then review the diff), and checks how many lines changed.
/// </summary>
public sealed class EditGoldenTests
{
    private sealed record Case(string Name, string Source, int ChangedLines, Func<XamlDocument, IReadOnlyList<SourceEdit>> Edit);

    private static XamlElement First(XamlDocument d, string name, int skip = 0) => d.Elements.Where(e => e.Name == name).Skip(skip).First();

    private static readonly Case[] Cases =
    [
        new("set-attribute-value", "handwritten/multiline-attributes.xaml", 1,
            d => XamlEditor.SetAttribute(d, First(d, "Rectangle"), "Canvas.Left", "55")),
        new("set-attribute-unchanged", "handwritten/multiline-attributes.xaml", 0,
            d => XamlEditor.SetAttribute(d, First(d, "Rectangle"), "Width", "120")),
        new("add-attribute-inline-single-quotes", "handwritten/single-quotes.xaml", 1,
            d => XamlEditor.SetAttribute(d, First(d, "Button"), "ToolTip", "Click 'OK'")),
        new("add-attribute-one-per-line", "handwritten/multiline-attributes.xaml", 2,
            d => XamlEditor.SetAttribute(d, First(d, "Rectangle"), "Opacity", "0.5")),
        new("add-attribute-crlf-bom", "handwritten/crlf-bom.xaml", 1,
            d => XamlEditor.SetAttribute(d, First(d, "TextBlock"), "Margin", "0,0,0,4")),
        new("set-attribute-escapes", "handwritten/entities.xaml", 1,
            d => XamlEditor.SetAttribute(d, First(d, "TextBlock"), "Text", "A & B <C> \"D\"")),
        new("remove-attribute-inline", "handwritten/tabs.xaml", 1,
            d => XamlEditor.RemoveAttribute(d, First(d, "Border"), "Height")),
        new("remove-attribute-own-line", "handwritten/multiline-attributes.xaml", 1,
            d => XamlEditor.RemoveAttribute(d, First(d, "Rectangle"), "x:Name")),
        new("insert-element-append", "handwritten/property-elements.xaml", 1,
            d => XamlEditor.InsertElement(d, First(d, "StackPanel"), 2, "<TextBlock Text=\"(3)\" Margin=\"6,0,0,0\"/>")),
        new("insert-element-first-tabs", "handwritten/tabs.xaml", 1,
            d => XamlEditor.InsertElement(d, First(d, "ListBox"), 0, "<ListBoxItem Content=\"Zero\"/>")),
        new("insert-element-into-empty", "handwritten/design-namespace.xaml", 3,
            d => XamlEditor.InsertElement(d, First(d, "Border"), 0, "<TextBlock Text=\"Inside\"/>")),
        new("insert-element-multiline-crlf", "handwritten/crlf-bom.xaml", 3,
            d => XamlEditor.InsertElement(d, First(d, "StackPanel"), 1, "<Button Content=\"More\">\n    <Button.ToolTip>Details</Button.ToolTip>\n</Button>")),
        new("insert-element-append-four-spaces", "handwritten/multiline-attributes.xaml", 1,
            d => XamlEditor.InsertElement(d, d.Root, 2, "<Line X1=\"0\" Y1=\"0\" X2=\"50\" Y2=\"50\" Stroke=\"Red\"/>")),
        new("remove-element-own-line", "handwritten/comments-cdata.xaml", 1,
            d => XamlEditor.RemoveElement(d, First(d, "Button"))),
        new("remove-element-multiline", "handwritten/property-elements.xaml", 8,
            d => XamlEditor.RemoveElement(d, First(d, "Rectangle"))),
        new("remove-element-with-trailing-comment", "handwritten/comments-cdata.xaml", 1,
            d => XamlEditor.RemoveElement(d, First(d, "TextBlock"))),
        new("move-element-reorder", "handwritten/tabs.xaml", 1,
            d => XamlEditor.MoveElement(d, First(d, "ListBoxItem", 1), First(d, "ListBox"), 0)),
        new("move-element-into-other-parent", "handwritten/design-namespace.xaml", 3,
            d => XamlEditor.MoveElement(d, First(d, "TextBlock"), First(d, "Border"), 0)),
        new("move-element-multiline-reindent", "handwritten/property-elements.xaml", 4,
            d => XamlEditor.MoveElement(d, First(d, "StackPanel"), d.Root, 0)),
        new("insert-element-after-property-elements", "handwritten/property-elements.xaml", 1,
            d => XamlEditor.InsertElement(d, d.Root, 0, "<Border Background=\"Gold\"/>")),
        // Phase 16r: a parent that shows text. A TextBlock's text becomes a Run, written as it was, and a new inline
        // follows it with no whitespace between them; a ContentControl's text is replaced.
        new("wrap-text-content-in-run", "handwritten/text-content.xaml", 1,
            d => XamlEditor.WrapTextContent(d, First(d, "TextBlock"), "Run")),
        new("insert-inline-after-run", "handwritten/text-content.xaml", 1,
            d =>
            {
                XamlDocument wrapped = d.Apply(XamlEditor.WrapTextContent(d, First(d, "TextBlock"), "Run"));
                IReadOnlyList<SourceEdit> after = XamlEditor.InsertAfter(wrapped, First(wrapped, "Run"), "<Hyperlink>Hyperlink</Hyperlink>");
                return [new SourceEdit(0, d.Text.Length, wrapped.Apply(after).Text)];
            }),
        new("remove-text-content", "handwritten/text-content.xaml", 1,
            d => XamlEditor.RemoveTextContent(d, First(d, "Button"))),
        new("remove-text-content-keeps-comments", "handwritten/text-content.xaml", 1,
            d => XamlEditor.RemoveTextContent(d, First(d, "Button", 1))),
        new("insert-element-after-comment", "handwritten/text-content.xaml", 3,
            d => XamlEditor.InsertElement(d, First(d, "Border"), 0, "<TextBlock Text=\"Inside\"/>")),
        new("edit-wpf-nt-sample", "wpf-nt/Apps-HelloWindow-MainWindow.xaml", 1,
            d => XamlEditor.SetAttribute(d, d.Root, "Title", "Edited by the designer")),
    ];

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (Case c in Cases)
        {
            data.Add(c.Name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void EditMatchesGoldenAndIsMinimal(string name)
    {
        Case c = Cases.Single(x => x.Name == name);
        byte[] sourceBytes = TestFiles.Read(c.Source);
        XamlDocument source = XamlDocument.Load(sourceBytes);
        XamlDocument result = source.Apply(c.Edit(source));
        byte[] output = result.Save();

        string golden = Path.Combine(TestFiles.Root, "Golden", "Edits", c.Name + ".xaml");
        if (Environment.GetEnvironmentVariable("WPFNT_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(golden)!);
            File.WriteAllBytes(golden, output);
        }

        Assert.True(File.Exists(golden), $"Golden file {c.Name}.xaml is missing; run with WPFNT_UPDATE_GOLDEN=1 and review it.");
        Assert.Equal(File.ReadAllBytes(golden), output);

        // Minimal: only the expected number of lines differ (lines added, removed or changed).
        Assert.Equal(c.ChangedLines, ChangedLines(source.Text, result.Text));

        // Encoding, BOM and line endings are kept, and the result is still well-formed.
        Assert.Equal(source.HasByteOrderMark, result.HasByteOrderMark);
        Assert.Equal(source.Encoding.WebName, result.Encoding.WebName);
        Assert.Equal(source.LineEnding, result.LineEnding);
        Assert.Equal(output, XamlDocument.Load(output).Save());
    }

    [Fact]
    public void RoundTripOfEditsRestoresTheOriginal()
    {
        XamlDocument source = XamlDocument.Load(TestFiles.Read("handwritten/multiline-attributes.xaml"));
        XamlDocument added = source.Apply(XamlEditor.SetAttribute(source, First(source, "Rectangle"), "Opacity", "0.5"));
        XamlDocument removed = added.Apply(XamlEditor.RemoveAttribute(added, First(added, "Rectangle"), "Opacity"));
        Assert.Equal(source.Text, removed.Text);
    }

    [Fact]
    public void InvalidEditsAreRefused()
    {
        XamlDocument d = XamlDocument.Load(TestFiles.Read("handwritten/property-elements.xaml"));
        Assert.Throws<InvalidOperationException>(() => XamlEditor.RemoveElement(d, d.Root));
        Assert.Throws<InvalidOperationException>(() => XamlEditor.MoveElement(d, First(d, "Button"), First(d, "StackPanel"), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => XamlEditor.InsertElement(d, d.Root, 99, "<Border/>"));
        XamlDocument e = XamlDocument.Load(TestFiles.Read("handwritten/entities.xaml"));
        Assert.Throws<InvalidOperationException>(() => XamlEditor.InsertElement(e, e.Elements.Last(), 0, "<Run/>"));
    }

    [Fact]
    public void IndentUnitIsDetected()
    {
        Assert.Equal("\t", XamlEditor.IndentUnit(XamlDocument.Load(TestFiles.Read("handwritten/tabs.xaml"))));
        Assert.Equal("  ", XamlEditor.IndentUnit(XamlDocument.Load(TestFiles.Read("handwritten/property-elements.xaml"))));
        Assert.Equal("    ", XamlEditor.IndentUnit(XamlDocument.Load(TestFiles.Read("handwritten/multiline-attributes.xaml"))));
    }

    // Number of lines in the longer of (removed, added) after stripping the common prefix and suffix, summed over
    // a simple LCS diff: counts every line that is not unchanged on both sides, as a reviewer would see it.
    private static int ChangedLines(string before, string after)
    {
        string[] a = before.Split('\n');
        string[] b = after.Split('\n');
        int[,] lcs = new int[a.Length + 1, b.Length + 1];
        for (int i = a.Length - 1; i >= 0; i--)
        {
            for (int j = b.Length - 1; j >= 0; j--)
            {
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        int common = lcs[0, 0];
        return Math.Max(a.Length - common, b.Length - common);
    }
}
