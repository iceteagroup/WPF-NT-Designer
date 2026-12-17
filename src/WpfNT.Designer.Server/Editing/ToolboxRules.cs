// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;

namespace WpfNT.Designer.Server.Editing;

/// <summary>
/// What makes a type a toolbox control, and how it is shown and dropped, from the type itself: nothing here names a
/// control. The WPF NT controls are the ones the project's WPF NT maps into WPF's XAML namespace
/// (<see cref="XmlnsDefinitionAttribute"/>): the WPF controls, WpfNt.Modern's (charts, gauges, KPI panels, Kanban,
/// Gantt...) and any other assembly of the package that does. The project's own controls and those of its references
/// (its NuGet packages and the projects it references) are found in the surface host with the same rule.
/// </summary>
internal static class ToolboxRules
{
    /// <summary>WPF's XAML namespace.</summary>
    public const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    // The assemblies whose types are WPF's own (PresentationCore and PresentationFramework): they are grouped by kind,
    // another library's by the library.
    private static readonly Assembly[] Core = [typeof(UIElement).Assembly, typeof(FrameworkElement).Assembly];

    // The order of the kind categories; a library's category comes after them.
    private static readonly string[] Kinds = ["Controls", "Text", "Items", "Containers", "Shapes", "Documents", "Elements"];

    private static readonly Lazy<Type[]> Framework = new(Discover);

    /// <summary>
    /// Gets the controls of the project's WPF NT that XAML creates in WPF's namespace, ordered by category and name:
    /// the ones <see cref="IsOffered"/> accepts, one per name (the name is what XAML resolves).
    /// </summary>
    public static IReadOnlyList<Type> FrameworkControls => Framework.Value;

    /// <summary>
    /// Whether a type is a toolbox control: public, concrete, not generic, not nested and creatable by XAML (a public
    /// parameterless constructor); a <see cref="FrameworkElement"/> or, with <paramref name="inlines"/>, an
    /// <see cref="Inline"/> (it drops into text); not a root (a <see cref="Window"/> or <see cref="Page"/>) unless it
    /// declares <c>[ToolboxItem]</c> itself; not hidden from designers (<c>[Obsolete]</c>, <c>[Browsable(false)]</c>,
    /// <c>[EditorBrowsable(Never)]</c>, <c>[DesignTimeVisible(false)]</c>); and a toolbox item
    /// (<see cref="IsToolboxItem"/>). What a library leaves out of the toolbox (its primitives, item containers,
    /// presenters, base classes) it says with <c>[ToolboxItem(false)]</c>.
    /// </summary>
    public static bool IsOffered(Type type, bool inlines = true)
    {
        try
        {
            if (type is not { IsPublic: true, IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false, IsNested: false }
                || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return false;
            }

            if (!typeof(FrameworkElement).IsAssignableFrom(type) && !(inlines && typeof(Inline).IsAssignableFrom(type)))
            {
                return false;
            }

            return (!typeof(Window).IsAssignableFrom(type) && !typeof(Page).IsAssignableFrom(type) || DeclaresToolboxItem(type))
                && !IsHidden(type)
                && IsToolboxItem(type);
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException or BadImageFormatException or AmbiguousMatchException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether <see cref="System.ComponentModel.ToolboxItemAttribute"/> lets a type into the toolbox, read with
    /// inheritance as Visual Studio does: the nearest declaration on the type or a base type decides;
    /// <c>[ToolboxItem(false)]</c> hides it, <c>[ToolboxItem(true)]</c> (or a toolbox item type) or no attribute shows
    /// it. A <c>[ToolboxItem(false)]</c> inherited from another assembly does not hide: a library that hides its base
    /// classes (WPF NT's Control, ContentControl, UserControl) does not hide the controls others derive from them.
    /// </summary>
    public static bool IsToolboxItem(Type type)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            CustomAttributeData? attribute;
            try
            {
                attribute = t.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == typeof(System.ComponentModel.ToolboxItemAttribute).FullName);
            }
            catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException or CustomAttributeFormatException)
            {
                return true;
            }

            if (attribute is null)
            {
                continue;
            }

            bool hidden = attribute.ConstructorArguments is [{ Value: false }];
            return !hidden || (t != type && t.Assembly != type.Assembly);
        }

        return true;
    }

    // Whether a type itself (not a base) carries [ToolboxItem]: a root type (a Window, a Page) that does is still an item.
    private static bool DeclaresToolboxItem(Type type)
    {
        try
        {
            return type.GetCustomAttributesData().Any(a => a.AttributeType.FullName == typeof(System.ComponentModel.ToolboxItemAttribute).FullName);
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException or CustomAttributeFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// The <see cref="System.ComponentModel.ToolboxItemFilterAttribute"/>s of a type, its base types' included (the
    /// attribute is inherited), one per filter string and type.
    /// </summary>
    public static System.ComponentModel.ToolboxItemFilterAttribute[] FiltersOf(Type type)
    {
        try
        {
            return [.. type.GetCustomAttributes<System.ComponentModel.ToolboxItemFilterAttribute>(inherit: true).DistinctBy(f => (f.FilterString, f.FilterType))];
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException or CustomAttributeFormatException)
        {
            return [];
        }
    }

    /// <summary>
    /// Whether an item is supported where the designer's filters apply, as Visual Studio matches
    /// <see cref="System.ComponentModel.ToolboxItemFilterAttribute"/>s (filters match by their string): a
    /// <c>Require</c> filter on either side needs a filter with the same string on the other, a <c>Prevent</c> filter
    /// on either side refuses one, <c>Allow</c> only matches. Null when a <c>Custom</c> filter on either side leaves it
    /// to the designer (and nothing refused the item first).
    /// </summary>
    /// <param name="designer">The filters of the designer: here, of the element items would be added to.</param>
    /// <param name="item">The item's filters.</param>
    public static bool? Supports(IReadOnlyCollection<System.ComponentModel.ToolboxItemFilterAttribute> designer, IReadOnlyCollection<System.ComponentModel.ToolboxItemFilterAttribute> item)
    {
        bool custom = false;
        foreach ((IReadOnlyCollection<System.ComponentModel.ToolboxItemFilterAttribute> own, IReadOnlyCollection<System.ComponentModel.ToolboxItemFilterAttribute> other) in new[] { (designer, item), (item, designer) })
        {
            foreach (System.ComponentModel.ToolboxItemFilterAttribute filter in own)
            {
                bool matched = other.Any(o => o.FilterString == filter.FilterString);
                switch (filter.FilterType)
                {
                    case System.ComponentModel.ToolboxItemFilterType.Require when !matched:
                    case System.ComponentModel.ToolboxItemFilterType.Prevent when matched:
                        return false;
                    case System.ComponentModel.ToolboxItemFilterType.Custom:
                        custom = true;
                        break;
                }
            }
        }

        return custom ? null : true;
    }

    /// <summary>Whether an element drops into text (an <see cref="Inline"/>: a Hyperlink, a Run).</summary>
    public static bool IsInline(Type type) => typeof(Inline).IsAssignableFrom(type);

    /// <summary>
    /// The toolbox category of a control: its <c>[Category]</c> (inherited); else, for a type of another library than
    /// WPF's own assemblies, the assembly's name; else its kind: text (inlines and text elements), items
    /// (items controls), containers (panels, decorators, headered and scrolling content), shapes, documents (document
    /// viewers and editors), controls, or other elements.
    /// </summary>
    public static string CategoryOf(Type type)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            if (AttributeString(t, "CategoryAttribute") is { } category)
            {
                return category;
            }
        }

        if (!Core.Contains(type.Assembly))
        {
            // A library groups under its name; WPF's own libraries (System.Windows.Controls.Ribbon) under their last
            // part ("Ribbon"), not the namespace-like assembly name.
            string? library = type.Assembly.GetName().Name;
            return library is null ? "Controls"
                : library.StartsWith("System.Windows.", StringComparison.Ordinal) ? library[(library.LastIndexOf('.') + 1)..]
                : library;
        }

        return KindOf(type);
    }

    /// <summary>The order of a category among the toolbox's: the kinds first, then the libraries by name.</summary>
    public static int RankOf(string category) => Array.IndexOf(Kinds, category) is int i and >= 0 ? i : Kinds.Length;

    /// <summary>
    /// How a control dropped without a size is sized: an inline is not placed; a control that shows one value or one
    /// line of input (a <see cref="System.Windows.Controls.Primitives.RangeBase"/>, a text entry: a control with a
    /// <c>PART_ContentHost</c> template part, a drop-down: an items control with a Popup template part, a menu bar, a
    /// separator) has no length of its own and gets only a length, keeping its natural height (<c>width</c>; an upright
    /// one, whose Orientation defaults to Vertical, gets a height: <c>height</c>), as Visual Studio drops a TextBox with
    /// <c>Width="120"</c>; an element that only arranges, frames or draws what it is given (a panel, a decorator, a
    /// shape, an items control, headered or scrolling content, a frame, a document viewer, an element that is neither a
    /// control nor text) gets a 100 by 100 box; a control or a text element keeps its natural size
    /// (<c>auto</c>: its template's and its initializers', as Visual Studio drops controls). A control whose
    /// initializers set its size or alignment (a GridSplitter) keeps them, and in a Grid goes into the cell under the
    /// drop point (DesignCommands).
    /// </summary>
    public static (double Width, double Height, string? Sizing) SizeOf(Type type) =>
        IsInline(type) ? (0, 0, null) : IsLine(type) ? (IsVertical(type) ? (24, 120, "height") : (120, 24, "width")) : HasOwnSize(type) ? (120, 40, "auto") : (100, 100, null);

    /// <summary>
    /// A control's description: its <c>[Description]</c>; else a sentence on its kind and what it derives from.
    /// </summary>
    public static string DescriptionOf(Type type)
    {
        if (AttributeString(type, "DescriptionAttribute") is { } description)
        {
            return description;
        }

        string what = type switch
        {
            _ when IsInline(type) => "Goes into text: drop it into a TextBlock.",
            _ when typeof(System.Windows.Controls.Panel).IsAssignableFrom(type) => "Arranges its children.",
            _ when typeof(Decorator).IsAssignableFrom(type) => "Frames or transforms one child.",
            _ when typeof(System.Windows.Shapes.Shape).IsAssignableFrom(type) => "Draws a shape.",
            _ when typeof(HeaderedItemsControl).IsAssignableFrom(type) => "Shows a header over a list of items.",
            _ when typeof(ItemsControl).IsAssignableFrom(type) => "Shows a list of items.",
            _ when typeof(HeaderedContentControl).IsAssignableFrom(type) => "Shows content under a header.",
            _ when IsDocumentHost(type) => "Shows or edits a document.",
            _ when typeof(ContentControl).IsAssignableFrom(type) => "Shows one piece of content.",
            _ when IsText(type) => "Shows text.",
            _ when typeof(Control).IsAssignableFrom(type) => "A control.",
            _ => "An element.",
        };
        return type.BaseType is { } baseType ? $"{what} Derives from {baseType.Name}." : what;
    }

    /// <summary>A [Description] or [Category] (read by name, so any such attribute counts) with its text, or null.</summary>
    public static string? AttributeString(Type type, string name)
    {
        try
        {
            return type.GetCustomAttributesData()
                .Where(a => a.AttributeType.Name == name && a.ConstructorArguments.Count == 1)
                .Select(a => a.ConstructorArguments[0].Value as string)
                .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException or CustomAttributeFormatException)
        {
            return null;
        }
    }

    private static string KindOf(Type type) => type switch
    {
        _ when IsInline(type) || IsText(type) => "Text",
        _ when typeof(System.Windows.Shapes.Shape).IsAssignableFrom(type) => "Shapes",
        _ when IsContainer(type) => "Containers",
        _ when typeof(ItemsControl).IsAssignableFrom(type) => "Items",
        _ when IsDocumentHost(type) => "Documents",
        _ when typeof(Control).IsAssignableFrom(type) => "Controls",
        _ => "Elements",
    };

    // A control of one value or one line: a range, a text entry, a drop-down, a menu bar, a separator.
    private static bool IsLine(Type type) =>
        typeof(Control).IsAssignableFrom(type) && !IsDocumentHost(type)
        && (typeof(System.Windows.Controls.Primitives.RangeBase).IsAssignableFrom(type)
            || typeof(System.Windows.Controls.Primitives.MenuBase).IsAssignableFrom(type)
            || typeof(Separator).IsAssignableFrom(type)
            || TemplateParts(type).Any(p => p.Name == "PART_ContentHost")
            || (typeof(ItemsControl).IsAssignableFrom(type) && TemplateParts(type).Any(p => typeof(System.Windows.Controls.Primitives.Popup).IsAssignableFrom(p.Type))));

    // Whether a control's Orientation defaults to Vertical (a ScrollBar): its one-line box stands upright.
    private static bool IsVertical(Type type)
    {
        try
        {
            if (type.GetField("OrientationProperty", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)?.GetValue(null) is not DependencyProperty orientation)
            {
                return false;
            }

            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(type.TypeHandle);
            return orientation.GetMetadata(type).DefaultValue is Orientation.Vertical;
        }
        catch (Exception e) when (e is TypeInitializationException or TypeLoadException or FileNotFoundException or FileLoadException or MemberAccessException)
        {
            return false;
        }
    }

    private static TemplatePartAttribute[] TemplateParts(Type type)
    {
        try
        {
            return [.. type.GetCustomAttributes<TemplatePartAttribute>(inherit: true)];
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException or CustomAttributeFormatException)
        {
            return [];
        }
    }

    private static bool HasOwnSize(Type type) =>
        typeof(Control).IsAssignableFrom(type)
            ? !IsContainer(type) && !typeof(ItemsControl).IsAssignableFrom(type) && !IsDocumentHost(type)
            : IsText(type);

    private static bool IsContainer(Type type) =>
        typeof(System.Windows.Controls.Panel).IsAssignableFrom(type)
        || typeof(Decorator).IsAssignableFrom(type)
        || typeof(HeaderedContentControl).IsAssignableFrom(type)
        || typeof(ScrollViewer).IsAssignableFrom(type)
        || typeof(Frame).IsAssignableFrom(type);

    // A text element that is not a control: its content is its text or its inlines (TextBlock, AccessText).
    private static bool IsText(Type type) =>
        !typeof(Control).IsAssignableFrom(type) && ContentPropertyOf(type) is "Text" or "Inlines";

    // A viewer or editor of a document: its content is a document, or it derives from DocumentViewerBase.
    private static bool IsDocumentHost(Type type) =>
        typeof(System.Windows.Controls.Primitives.DocumentViewerBase).IsAssignableFrom(type) || ContentPropertyOf(type) == "Document";

    private static string? ContentPropertyOf(Type type)
    {
        try
        {
            return type.GetCustomAttribute<ContentPropertyAttribute>(inherit: true)?.Name;
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException or CustomAttributeFormatException)
        {
            return null;
        }
    }

    // Designer metadata that hides a type (read by name, so any assembly's attributes count).
    private static bool IsHidden(Type type)
    {
        foreach (CustomAttributeData a in type.GetCustomAttributesData())
        {
            object? value = a.ConstructorArguments.Count == 1 ? a.ConstructorArguments[0].Value : null;
            bool hidden = a.AttributeType.Name switch
            {
                "ObsoleteAttribute" => true,
                "BrowsableAttribute" or "DesignTimeVisibleAttribute" => value is false,
                "EditorBrowsableAttribute" => value is int state && state == (int)System.ComponentModel.EditorBrowsableState.Never,
                _ => false,
            };
            if (hidden)
            {
                return true;
            }
        }

        return false;
    }

    // The WPF NT assemblies that map CLR namespaces into WPF's XAML namespace, from the folder WPF NT is loaded from (the
    // project's package, or the server's own build), and their offered controls in those namespaces.
    private static Type[] Discover()
    {
        var assemblies = new List<Assembly>();
        string? folder = Path.GetDirectoryName(typeof(FrameworkElement).Assembly.Location);
        IEnumerable<string> files = folder is not null && Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.dll") : [];
        foreach (string file in files.Where(MapsPresentation).Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                assemblies.Add(AssemblyLoadContext.Default.LoadFromAssemblyName(AssemblyName.GetAssemblyName(file)));
            }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
            {
            }
        }

        foreach (Assembly core in Core.Where(c => !assemblies.Contains(c)))
        {
            assemblies.Add(core);
        }

        var byName = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (Assembly assembly in assemblies)
        {
            HashSet<string> namespaces;
            Type[] types;
            try
            {
                namespaces = [.. assembly.GetCustomAttributes<XmlnsDefinitionAttribute>()
                    .Where(x => x.XmlNamespace == Presentation && (x.AssemblyName is null || x.AssemblyName == assembly.GetName().Name))
                    .Select(x => x.ClrNamespace)];
                types = assembly.GetExportedTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.OfType<Type>()];
                namespaces = [];
            }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or TypeLoadException or CustomAttributeFormatException)
            {
                continue;
            }

            foreach (Type type in types.Where(t => t.Namespace is { } ns && namespaces.Contains(ns) && IsOffered(t)))
            {
                byName.TryAdd(type.Name, type);
            }
        }

        return [.. byName.Values.OrderBy(t => RankOf(CategoryOf(t))).ThenBy(CategoryOf, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal)];
    }

    // Whether an assembly file maps a CLR namespace into WPF's XAML namespace, read from its metadata without loading it
    // (the folder also has native and unrelated files).
    private static bool MapsPresentation(string file)
    {
        try
        {
            using FileStream stream = File.OpenRead(file);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
            {
                return false;
            }

            MetadataReader metadata = pe.GetMetadataReader();
            if (!metadata.IsAssembly)
            {
                return false;
            }

            foreach (CustomAttributeHandle handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
            {
                CustomAttribute attribute = metadata.GetCustomAttribute(handle);
                if (AttributeTypeName(metadata, attribute) != nameof(XmlnsDefinitionAttribute))
                {
                    continue;
                }

                BlobReader blob = metadata.GetBlobReader(attribute.Value);
                if (blob.ReadUInt16() == 1 && blob.ReadSerializedString() == Presentation)
                {
                    return true;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
        }

        return false;
    }

    private static string? AttributeTypeName(MetadataReader metadata, CustomAttribute attribute)
    {
        switch (attribute.Constructor.Kind)
        {
            case HandleKind.MemberReference:
                EntityHandle parent = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                return parent.Kind == HandleKind.TypeReference ? metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name) : null;
            case HandleKind.MethodDefinition:
                TypeDefinitionHandle type = metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType();
                return metadata.GetString(metadata.GetTypeDefinition(type).Name);
            default:
                return null;
        }
    }
}
