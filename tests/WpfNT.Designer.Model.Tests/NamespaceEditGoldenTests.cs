// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model.Tests;

/// <summary>
/// Phase 16r: documents without WPF's default namespace, and vendor types. Each case edits a document through the
/// designer's commands and compares the whole result with a golden file (Golden/Namespaces/&lt;case&gt;.xaml;
/// WPFNT_UPDATE_GOLDEN=1 rewrites them, then review the diff); the result must load again with no problem. These are the
/// edit golden tests of the phase file that need the model and types (EditGoldenTests in Serialization.Tests have neither).
/// </summary>
public sealed class NamespaceEditGoldenTests : IDisposable
{
    private const string Prefixed = """
        <wpf:Canvas xmlns:wpf="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="400" Height="300">
            <wpf:Button x:Name="ok" wpf:Canvas.Left="20" wpf:Canvas.Top="20" Width="80" Height="24" Background="Red" Content="OK"/>
        </wpf:Canvas>
        """;

    private const string Plain = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
            <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="80" Height="24" Content="OK"/>
        </Canvas>
        """;

    private static readonly string RepoRoot = typeof(NamespaceEditGoldenTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepoRoot").Value!;

    private readonly UiThread ui = UiThread.Start("Namespace golden test UI");

    public void Dispose() => ui.Dispose();

    [Fact]
    public Task ADropIntoADocumentWhoseWpfNamespaceHasAPrefix() => Check("drop-prefixed-wpf", Prefixed, doc =>
        doc.Commands.Add(typeof(Border), 0, new Rect(200, 100, 0, 0), new Size(100, 100)));

    [Fact]
    public Task AVendorControlIsWrittenWithItsXmlnsDefinitionUriAndPrefix() => Check("drop-vendor-xmlns-definition", Plain, doc =>
        doc.Commands.Add(typeof(Vendor.Gauge), 0, new Rect(20, 200, 0, 0), new Size(120, 16)), vendor: true);

    [Fact]
    public Task AVendorControlInAPrefixedDocumentGetsItsOwnPrefixToo() => Check("drop-vendor-prefixed-wpf", Prefixed, doc =>
        doc.Commands.Add(typeof(Vendor.Gauge), 0, new Rect(20, 200, 0, 0), new Size(120, 16)), vendor: true);

    [Fact]
    public Task AStyleResourceInADocumentWhoseWpfNamespaceHasAPrefix() => Check("resource-style-prefixed-wpf", Prefixed, doc =>
        doc.Commands.CreateStyleResource(doc.IndexOf("ok"), "styleEmpty", null, applyToAll: false).Result);

    [Fact]
    public Task AValueConvertedToAResourceInADocumentWhoseWpfNamespaceHasAPrefix() => Check("resource-convert-prefixed-wpf", Prefixed, doc =>
        doc.Commands.ConvertToResource(doc.IndexOf("ok"), "Background", null).Result);

    [Fact]
    public Task ABoundControlInADocumentWhoseWpfNamespaceHasAPrefix() => Check("bound-control-prefixed-wpf", Prefixed, doc =>
        doc.Commands.AddMarkup("Bind Name", "<TextBox Text=\"{Binding Name}\" Grid.Row=\"1\"/>", 0, new Rect(20, 100, 0, 0), new Size(120, 24)));

    [Fact]
    public Task AnEscapedLiteralIsNotTakenForAMarkupExtension() => ui.InvokeAsync(() =>
    {
        var doc = new LiveDocument(Prefixed);
        doc.Commands.AddMarkup("Add", "<TextBlock Text=\"{}{Binding Name}\" ToolTip=\"{Binding Name}\"/>", 0, new Rect(20, 100, 0, 0), new Size(120, 24));
        Assert.Contains("<wpf:TextBlock Text=\"{}{Binding Name}\" ToolTip=\"{wpf:Binding Name}\"", doc.Text, StringComparison.Ordinal);
        return true;
    });

    [Fact]
    public Task ACopyOfAStyleStillNeedsWpfAsTheDefaultNamespace() => ui.InvokeAsync(() =>
    {
        var doc = new LiveDocument(Prefixed);
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => doc.Commands.CreateStyleResource(doc.IndexOf("ok"), "styleCopy", null, applyToAll: false));
        Assert.Contains("Create Empty works with a prefix", e.Message, StringComparison.Ordinal);
        return true;
    });

    private Task Check(string name, string source, Func<LiveDocument, CommandResult> edit, bool vendor = false) => ui.InvokeAsync(() =>
    {
        var doc = new LiveDocument(source, vendor ? f => f.AddAssembly(typeof(Vendor.Design.GaugeMetadata).Assembly) : null);
        edit(doc);
        Assert.Empty(doc.Features.Failures);
        string golden = Path.Combine(RepoRoot, "tests", "WpfNT.Designer.Model.Tests", "Golden", "Namespaces", name + ".xaml");
        if (Environment.GetEnvironmentVariable("WPFNT_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(golden)!);
            File.WriteAllText(golden, doc.Text);
        }

        Assert.True(File.Exists(golden), $"Golden file {name}.xaml is missing; run with WPFNT_UPDATE_GOLDEN=1 and review it.");
        Assert.Equal(File.ReadAllText(golden), doc.Text);

        // What was written loads again, with nothing to report.
        LoadResult reloaded = XamlLoader.Load(XamlDocument.Parse(doc.Text));
        Assert.True(reloaded.Diagnostics.Count == 0, string.Join("\n", reloaded.Diagnostics.Select(d => d.Message)));
        return true;
    });
}
