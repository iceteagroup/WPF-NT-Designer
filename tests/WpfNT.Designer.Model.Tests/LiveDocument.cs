// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using WpfNT.Designer.Design;
using WpfNT.Designer.Extensibility;
using WpfNT.Designer.Extensibility.Model;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Model.Tests;

/// <summary>A document loaded and laid out like the surface host does it, with the built-in features. UI thread only.</summary>
internal sealed class LiveDocument
{
    private readonly Dictionary<int, FrameworkElement> live = [];

    public LiveDocument(string xaml, Action<FeatureHost>? configure = null)
    {
        XamlDocument document = XamlDocument.Parse(xaml.ReplaceLineEndings("\n"));
        LoadResult load = XamlLoader.Load(document);
        Root = load.Root;
        Root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Root.Arrange(new Rect(Root.DesiredSize));
        Root.UpdateLayout();
        foreach ((object instance, XamlElement element) in load.Nodes)
        {
            if (instance is FrameworkElement fe && !live.ContainsKey(element.Index))
            {
                live[element.Index] = fe;
            }
        }

        Features = new FeatureHost();
        Features.AddAssembly(typeof(BuiltInMetadata).Assembly);
        configure?.Invoke(Features);
        Model = new XamlModelService(document, new EditingContext(), item => item.LoadIndex >= 0 && live.TryGetValue(item.LoadIndex, out FrameworkElement? fe) ? new View(fe, Root) : null);
        Commands = new DesignCommands(Model, Features);
    }

    public FrameworkElement Root { get; }

    public FeatureHost Features { get; }

    public XamlModelService Model { get; }

    public DesignCommands Commands { get; }

    public string Text => Model.Document.Text;

    public int IndexOf(string name) => ((XamlModelItem)Model.FromName(name)!).Element.Index;

    private sealed class View(FrameworkElement element, FrameworkElement root) : ViewItem
    {
        public override object PlatformObject => element;

        public override Rect Bounds => element == root
            ? new Rect(0, 0, element.ActualWidth, element.ActualHeight)
            : element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

        public override Thickness Margin => element.Margin;

        public override Rect ContentBounds => Bounds;

        public override double? Baseline => null;
    }
}
