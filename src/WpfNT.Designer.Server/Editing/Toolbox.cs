// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Editing;

/// <summary>
/// The toolbox: the common WPF controls by category, then the project's own controls (Phase 9c), with the size a drop
/// without a size gets and an icon id the client draws. What a new control looks like comes from its default
/// initializers (WpfNT.Designer.Design).
/// </summary>
internal static class Toolbox
{
    /// <summary>A toolbox item: the element it creates (XAML namespace and name), its size when dropped without one, and its icon.</summary>
    public sealed record Item(string Id, string DisplayName, string Category, string TypeName, double Width, double Height, string? IconId = null, string? TypeNamespace = null)
    {
        /// <summary>Gets a one-line description, shown in the item's tooltip.</summary>
        public string? Description { get; init; }

        /// <summary>Gets where the control comes from (the tooltip's provenance): its type and assembly.</summary>
        public Provenance? Origin { get; init; }

        /// <summary>Gets the control's own icon as a data URI, if it has one.</summary>
        public string? IconUri { get; init; }

        /// <summary>Gets a value indicating whether the item is an inline (a Hyperlink; Phase 16r): it is dropped into text, a TextBlock.</summary>
        public bool IsInline { get; init; }

        /// <summary>Gets how a drop without a size sizes it: null (<see cref="Width"/> and <see cref="Height"/>), "auto" or "cell" (Phase 16o).</summary>
        public string? Sizing { get; init; }
    }

    /// <summary>Where a toolbox control comes from: its full type name, its assembly and version, and the source (WPF NT or the project).</summary>
    public sealed record Provenance(string FullName, string Assembly, string? Version, string Source);

    /// <summary>The source of the built-in controls.</summary>
    public const string BuiltInSource = "WPF NT";

    // One line per built-in control, for the tooltip.
    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.Ordinal)
    {
        ["Button"] = "A button that raises Click when pressed.",
        ["ToggleButton"] = "A button that stays pressed until it is clicked again.",
        ["RepeatButton"] = "A button that raises Click repeatedly while it is held down.",
        ["CheckBox"] = "A box the user checks or clears.",
        ["RadioButton"] = "One choice out of a group of options.",
        ["Label"] = "A caption for another control, with an access key.",
        ["TextBlock"] = "Read-only text.",
        ["TextBox"] = "Editable text.",
        ["PasswordBox"] = "Text entry that masks what is typed.",
        ["ComboBox"] = "A drop-down list to pick one item from.",
        ["Slider"] = "Picks a value by moving a thumb along a track.",
        ["ProgressBar"] = "Shows how far an operation has got.",
        ["Image"] = "Shows a bitmap or a drawing.",
        ["Separator"] = "A line between groups of items.",
        ["ListBox"] = "A list of items to select from.",
        ["ListView"] = "A list of items, optionally shown with columns.",
        ["TreeView"] = "Items in a tree that expands and collapses.",
        ["DataGrid"] = "Rows and columns of data.",
        ["TabControl"] = "Pages on tabs, one shown at a time.",
        ["TabItem"] = "A page of a TabControl; drop it on a TabControl.",
        ["Menu"] = "A menu bar with drop-down menus.",
        ["ToolBar"] = "A strip of command buttons.",
        ["StatusBar"] = "A bar of status information along the bottom of a window.",
        ["Border"] = "Draws a border and a background around one child.",
        ["Grid"] = "Arranges children in rows and columns.",
        ["Canvas"] = "Places children at explicit coordinates.",
        ["StackPanel"] = "Stacks children vertically or horizontally.",
        ["DockPanel"] = "Docks children to the edges; the last one fills the rest.",
        ["WrapPanel"] = "Lays out children in a line that wraps.",
        ["UniformGrid"] = "Arranges children in cells of equal size.",
        ["GroupBox"] = "A frame with a header around one child.",
        ["Expander"] = "A header that shows or hides its content.",
        ["ScrollViewer"] = "Scrolls content that is larger than the view.",
        ["Viewbox"] = "Stretches and scales one child to fill the space.",
        ["Rectangle"] = "A rectangle shape.",
        ["Ellipse"] = "An ellipse shape.",
        ["Line"] = "A straight line between two points.",
        ["Calendar"] = "A month calendar to pick a date from.",
        ["DatePicker"] = "A text box with a drop-down calendar to pick a date.",
        ["RichTextBox"] = "Editable formatted text in a FlowDocument.",
        ["ScrollBar"] = "A bar with a thumb that scrolls a range of values.",
        ["ContentControl"] = "Shows one piece of content, laid out by a template.",
        ["GridSplitter"] = "Resizes the rows or columns of a Grid by dragging.",
        ["Popup"] = "Content in a floating window above the others.",
        ["ToolBarTray"] = "Arranges toolbars in bands.",
        ["DocumentViewer"] = "Shows a fixed (paginated) document.",
        ["FlowDocumentReader"] = "Shows a FlowDocument, with a choice of viewing modes.",
        ["FlowDocumentScrollViewer"] = "Shows a FlowDocument as one scrolling page.",
        ["FlowDocumentPageViewer"] = "Shows a FlowDocument one page at a time.",
        ["Frame"] = "Hosts pages and navigates between them.",
        ["MediaElement"] = "Plays audio or video.",
        ["InkCanvas"] = "Collects and shows ink strokes.",
        ["Viewport3D"] = "Shows 3D content.",
        ["Polygon"] = "A closed shape of connected straight lines.",
        ["Polyline"] = "A series of connected straight lines.",
        ["Path"] = "A shape drawn from geometry data.",
        ["Hyperlink"] = "A link inside text; drop it into a TextBlock.",
    };

    // The WPF NT assemblies the built-in controls come from (all of them reference these three).
    private static readonly Assembly[] FrameworkAssemblies =
    [
        typeof(System.Windows.Controls.Button).Assembly,
        typeof(System.Windows.Shapes.Rectangle).Assembly,
        typeof(System.Windows.FrameworkElement).Assembly,
    ];

    private static readonly string[] FrameworkNamespaces = ["System.Windows.Controls.", "System.Windows.Controls.Primitives.", "System.Windows.Shapes.", "System.Windows."];

    // Where the built-in inlines come from (Phase 16r); not searched for Choose Items' controls.
    private const string DocumentsNamespace = "System.Windows.Documents.";

    /// <summary>The type, assembly and version a built-in control comes from, or null when WPF NT has no such type.</summary>
    public static Provenance? BuiltInOrigin(string typeName)
    {
        foreach (string ns in FrameworkNamespaces.Append(DocumentsNamespace))
        {
            foreach (Assembly assembly in FrameworkAssemblies.Distinct())
            {
                if (assembly.GetType(ns + typeName, throwOnError: false) is { } type)
                {
                    AssemblyName name = type.Assembly.GetName();
                    return new Provenance(type.FullName!, name.Name ?? string.Empty, name.Version?.ToString(), BuiltInSource);
                }
            }
        }

        return null;
    }

    /// <summary>The prefix of the ids of the project's own controls: <c>project:Assembly:Namespace.Type</c>.</summary>
    public const string ProjectPrefix = "project:";

    public static readonly IReadOnlyList<Item> Items =
    [
        new("wpf:Button", "Button", "Common", "Button", 75, 24),
        new("wpf:ToggleButton", "ToggleButton", "Common", "ToggleButton", 90, 24),
        new("wpf:RepeatButton", "RepeatButton", "Common", "RepeatButton", 90, 24),
        new("wpf:CheckBox", "CheckBox", "Common", "CheckBox", 90, 20),
        new("wpf:RadioButton", "RadioButton", "Common", "RadioButton", 100, 20),
        new("wpf:Label", "Label", "Common", "Label", 80, 26),
        new("wpf:TextBlock", "TextBlock", "Common", "TextBlock", 80, 20),
        new("wpf:TextBox", "TextBox", "Common", "TextBox", 120, 24),
        new("wpf:PasswordBox", "PasswordBox", "Common", "PasswordBox", 120, 24),
        new("wpf:ComboBox", "ComboBox", "Common", "ComboBox", 120, 24),
        new("wpf:Slider", "Slider", "Common", "Slider", 120, 24),
        new("wpf:ProgressBar", "ProgressBar", "Common", "ProgressBar", 120, 12),
        new("wpf:Image", "Image", "Common", "Image", 100, 100),
        new("wpf:Separator", "Separator", "Common", "Separator", 120, 6),
        new("wpf:ListBox", "ListBox", "Items", "ListBox", 120, 100),
        new("wpf:ListView", "ListView", "Items", "ListView", 160, 120),
        new("wpf:TreeView", "TreeView", "Items", "TreeView", 160, 120),
        new("wpf:DataGrid", "DataGrid", "Items", "DataGrid", 240, 140),
        new("wpf:TabControl", "TabControl", "Items", "TabControl", 200, 140),
        new("wpf:TabItem", "TabItem", "Items", "TabItem", 100, 60),
        new("wpf:Menu", "Menu", "Menus and toolbars", "Menu", 200, 22),
        new("wpf:ToolBar", "ToolBar", "Menus and toolbars", "ToolBar", 200, 28),
        new("wpf:StatusBar", "StatusBar", "Menus and toolbars", "StatusBar", 200, 24),
        new("wpf:Border", "Border", "Containers", "Border", 100, 100),
        new("wpf:Grid", "Grid", "Containers", "Grid", 100, 100),
        new("wpf:Canvas", "Canvas", "Containers", "Canvas", 100, 100),
        new("wpf:StackPanel", "StackPanel", "Containers", "StackPanel", 100, 100),
        new("wpf:DockPanel", "DockPanel", "Containers", "DockPanel", 120, 100),
        new("wpf:WrapPanel", "WrapPanel", "Containers", "WrapPanel", 120, 100),
        new("wpf:UniformGrid", "UniformGrid", "Containers", "UniformGrid", 120, 100),
        new("wpf:GroupBox", "GroupBox", "Containers", "GroupBox", 140, 100),
        new("wpf:Expander", "Expander", "Containers", "Expander", 140, 100),
        new("wpf:ScrollViewer", "ScrollViewer", "Containers", "ScrollViewer", 140, 100),
        new("wpf:Viewbox", "Viewbox", "Containers", "Viewbox", 100, 100),
        new("wpf:Rectangle", "Rectangle", "Shapes", "Rectangle", 100, 60),
        new("wpf:Ellipse", "Ellipse", "Shapes", "Ellipse", 60, 60),
        new("wpf:Line", "Line", "Shapes", "Line", 100, 2),

        // Phase 16o: the rest of Visual Studio's "All WPF Controls" that WPF NT renders (WebBrowser does not: D-106).
        new("wpf:Calendar", "Calendar", "Common", "Calendar", 180, 170) { Sizing = "auto" },
        new("wpf:DatePicker", "DatePicker", "Common", "DatePicker", 120, 24) { Sizing = "auto" },
        new("wpf:RichTextBox", "RichTextBox", "Common", "RichTextBox", 100, 100),
        new("wpf:ScrollBar", "ScrollBar", "Common", "ScrollBar", 18, 100),
        new("wpf:ContentControl", "ContentControl", "Containers", "ContentControl", 120, 100),
        new("wpf:GridSplitter", "GridSplitter", "Containers", "GridSplitter", 5, 100) { Sizing = "cell" },
        new("wpf:Popup", "Popup", "Containers", "Popup", 100, 100),
        new("wpf:ToolBarTray", "ToolBarTray", "Menus and toolbars", "ToolBarTray", 200, 30),
        new("wpf:DocumentViewer", "DocumentViewer", "Documents", "DocumentViewer", 200, 150),
        new("wpf:FlowDocumentReader", "FlowDocumentReader", "Documents", "FlowDocumentReader", 200, 150),
        new("wpf:FlowDocumentScrollViewer", "FlowDocumentScrollViewer", "Documents", "FlowDocumentScrollViewer", 200, 150),
        new("wpf:FlowDocumentPageViewer", "FlowDocumentPageViewer", "Documents", "FlowDocumentPageViewer", 200, 150),
        new("wpf:Frame", "Frame", "Media", "Frame", 100, 100),
        new("wpf:MediaElement", "MediaElement", "Media", "MediaElement", 100, 100),
        new("wpf:InkCanvas", "InkCanvas", "Media", "InkCanvas", 100, 100),
        new("wpf:Viewport3D", "Viewport3D", "Media", "Viewport3D", 100, 100),
        new("wpf:Polygon", "Polygon", "Shapes", "Polygon", 100, 50),
        new("wpf:Polyline", "Polyline", "Shapes", "Polyline", 100, 50),
        new("wpf:Path", "Path", "Shapes", "Path", 50, 50),

        // Phase 16r: an inline, dropped into a TextBlock (whose text becomes a Run).
        new("wpf:Hyperlink", "Hyperlink", "Common", "Hyperlink", 0, 0) { IsInline = true },
    ];

    /// <summary>The category of the controls added with Choose Items (Phase 16o).</summary>
    public const string ChosenCategory = "Chosen items";

    // WPF NT controls Choose Items does not offer: WebBrowser cannot be initialized outside Windows; a context
    // menu and a tooltip are property values, not children (Phase 16q).
    private static readonly HashSet<string> NotOffered = new(StringComparer.Ordinal) { "WebBrowser", "ContextMenu", "ToolTip" };

    /// <summary>Gets a value indicating whether an id is one of the built-in items.</summary>
    public static bool IsBuiltIn(string id) => Items.Any(i => i.Id == id);

    private static readonly Lazy<Type[]> WpfControls = new(() =>
    [
        .. FrameworkAssemblies.Distinct()
            .SelectMany(a => a.GetExportedTypes())
            .Where(t => t is { IsAbstract: false, IsGenericTypeDefinition: false, IsNested: false }
                && FrameworkNamespaces.Contains(t.Namespace + ".")
                && typeof(System.Windows.FrameworkElement).IsAssignableFrom(t)
                && !typeof(System.Windows.Window).IsAssignableFrom(t)
                && !typeof(System.Windows.Controls.Page).IsAssignableFrom(t)
                && !NotOffered.Contains(t.Name)
                && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.Name, StringComparer.Ordinal),
    ]);

    /// <summary>The WPF NT controls Choose Items offers: public, concrete elements of the WPF namespace with a public default constructor.</summary>
    public static IReadOnlyList<Type> WpfChoices => WpfControls.Value;

    /// <summary>A built-in item, a WPF NT control added with Choose Items, or a project control by its id.</summary>
    public static Item? Find(string id)
    {
        if (Items.FirstOrDefault(i => i.Id == id) is { } builtIn)
        {
            return builtIn;
        }

        if (id.StartsWith("wpf:", StringComparison.Ordinal))
        {
            string wpfName = id[4..];
            return WpfChoices.Any(t => t.Name == wpfName) ? new Item(id, wpfName, ChosenCategory, wpfName, 120, 40) : null;
        }

        // project:Assembly:Namespace.Type
        if (!id.StartsWith(ProjectPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        string[] parts = id[ProjectPrefix.Length..].Split(':', 2);
        int dot = parts.Length == 2 ? parts[1].LastIndexOf('.') : -1;
        if (dot <= 0)
        {
            return null;
        }

        string name = parts[1][(dot + 1)..];
        return new Item(id, name, "Project", name, 120, 40, "custom", $"clr-namespace:{parts[1][..dot]};assembly={parts[0]}") { Sizing = "auto" };
    }

    /// <summary>The XAML namespace and name of an item's control (Phase 16e: what editors offer for new items).</summary>
    public static HostTypeRef TypeRef(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id.StartsWith(ProjectPrefix, StringComparison.Ordinal) && Find(item.Id) is { TypeNamespace: { } ns } parsed)
        {
            return new HostTypeRef(ns, parsed.TypeName);
        }

        return new HostTypeRef(item.TypeNamespace ?? "http://schemas.microsoft.com/winfx/2006/xaml/presentation", item.TypeName);
    }

    /// <summary>The project's controls as toolbox items (from the surface host).</summary>
    public static IEnumerable<Item> ProjectItems(IEnumerable<HostToolboxType> types) =>
        types.Select(t => new Item($"{ProjectPrefix}{t.Assembly}:{t.FullName}", t.FullName[(t.FullName.LastIndexOf('.') + 1)..], "Project", t.FullName, 120, 40, "custom")
        {
            // A project control keeps its own size (its constructor's or its content's), as in Visual Studio.
            Sizing = "auto",
            Description = t.Description,
            IconUri = t.Icon,
            Origin = new Provenance(t.FullName, t.Assembly, t.Version, $"Project ({t.FileName ?? t.Assembly + ".dll"})"),
        });

    public static ToolboxListResult List(IEnumerable<Item> project) => List(project, new ToolboxSelection(), []);

    /// <summary>
    /// The toolbox of a project: the built-in items it did not remove, its own controls, then the controls it added
    /// with Choose Items (described from <paramref name="referenced"/> when they come from a referenced assembly).
    /// </summary>
    public static ToolboxListResult List(IEnumerable<Item> project, ToolboxSelection selection, IEnumerable<HostToolboxType> referenced) =>
        new() { Items = [.. Entries(project, selection, referenced).Select(Describe)] };

    /// <summary>The items of <see cref="List(IEnumerable{Item}, ToolboxSelection, IEnumerable{HostToolboxType})"/>, before they are described (XAML completion uses their types; Phase 16f).</summary>
    public static IEnumerable<Item> Entries(IEnumerable<Item> project, ToolboxSelection selection, IEnumerable<HostToolboxType> referenced)
    {
        Item[] own = [.. project];
        var chosen = new List<Item>();
        foreach (string id in selection.Added)
        {
            if (own.Any(i => i.Id == id) || Find(id) is not { } item || IsBuiltIn(id))
            {
                continue;
            }

            if (item.TypeNamespace is not null)
            {
                // A control of a referenced assembly: listed only while the project still references it.
                HostToolboxType? type = referenced.FirstOrDefault(t => $"{ProjectPrefix}{t.Assembly}:{t.FullName}" == id);
                if (type is null)
                {
                    continue;
                }

                item = item with
                {
                    Category = ChosenCategory,
                    Description = type.Description,
                    Origin = new Provenance(type.FullName, type.Assembly, type.Version, $"Reference ({type.FileName ?? type.Assembly + ".dll"})"),
                };
            }

            chosen.Add(item);
        }

        return Items.Where(i => !selection.Removed.Contains(i.Id)).Concat(own).Concat(chosen);
    }

    /// <summary>What Choose Items offers: WPF NT's controls and those of the referenced assemblies, each with whether it is in the toolbox.</summary>
    public static ToolboxChooseResult Choices(ToolboxSelection selection, IEnumerable<HostToolboxType> referenced)
    {
        IEnumerable<Protocol.Messages.ToolboxChoice> wpf = WpfChoices.Select(t =>
        {
            string id = "wpf:" + t.Name;
            AssemblyName name = t.Assembly.GetName();
            return new Protocol.Messages.ToolboxChoice
            {
                Id = id,
                DisplayName = t.Name,
                TypeName = t.FullName!,
                AssemblyName = name.Name ?? string.Empty,
                AssemblyVersion = name.Version?.ToString(),
                Chosen = IsBuiltIn(id) ? !selection.Removed.Contains(id) : selection.Added.Contains(id),
            };
        });
        IEnumerable<Protocol.Messages.ToolboxChoice> references = referenced.Select(t =>
        {
            string id = $"{ProjectPrefix}{t.Assembly}:{t.FullName}";
            return new Protocol.Messages.ToolboxChoice
            {
                Id = id,
                DisplayName = t.FullName[(t.FullName.LastIndexOf('.') + 1)..],
                TypeName = t.FullName,
                AssemblyName = t.Assembly,
                AssemblyVersion = t.Version,
                Chosen = selection.Added.Contains(id),
            };
        });
        // A stored choice that is no longer offered (its assembly is not referenced any more, or not built yet) is
        // still listed, as chosen, so the dialog can take it out; it is never pruned without the user.
        Protocol.Messages.ToolboxChoice[] offered = [.. wpf.Concat(references)];
        IEnumerable<Protocol.Messages.ToolboxChoice> stale = selection.Added.Distinct(StringComparer.Ordinal)
            .Where(id => !offered.Any(c => c.Id == id))
            .Select(id =>
            {
                (string assembly, string typeName) = id.StartsWith(ProjectPrefix, StringComparison.Ordinal) && id[ProjectPrefix.Length..].Split(':', 2) is [string a, string t]
                    ? (a, t)
                    : (string.Empty, id.StartsWith("wpf:", StringComparison.Ordinal) ? id[4..] : id);
                return new Protocol.Messages.ToolboxChoice
                {
                    Id = id,
                    DisplayName = typeName[(typeName.LastIndexOf('.') + 1)..],
                    TypeName = typeName,
                    AssemblyName = assembly,
                    Chosen = true,
                };
            });
        return new ToolboxChooseResult
        {
            Controls = [.. offered.Concat(stale).OrderBy(c => c.AssemblyName, StringComparer.Ordinal).ThenBy(c => c.DisplayName, StringComparer.Ordinal)],
        };
    }

    private static ToolboxItem Describe(Item i)
    {
        Provenance? origin = i.Origin ?? BuiltInOrigin(i.TypeName);
        return new ToolboxItem
        {
            Id = i.Id,
            DisplayName = i.DisplayName,
            Category = i.Category,
            IconId = i.IconId ?? i.TypeName.ToLowerInvariant(),
            IconUri = i.IconUri,
            Description = i.Description ?? Descriptions.GetValueOrDefault(i.TypeName),
            TypeName = origin?.FullName,
            AssemblyName = origin?.Assembly,
            AssemblyVersion = origin?.Version,
            Source = origin?.Source,
        };
    }
}
