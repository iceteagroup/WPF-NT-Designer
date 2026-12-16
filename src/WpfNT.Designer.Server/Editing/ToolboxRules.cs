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

    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.Instance;

    // The assemblies whose types are WPF's own (PresentationCore and PresentationFramework): they are grouped by kind,
    // another library's by the library.
    private static readonly Assembly[] Core = [typeof(UIElement).Assembly, typeof(FrameworkElement).Assembly];

    // The order of the kind categories; a library's category comes after them.
    private static readonly string[] Kinds = ["Controls", "Text", "Items", "Containers", "Shapes", "Documents", "Elements"];

    private static readonly Lazy<(Type[] Controls, HashSet<Type> Parts, HashSet<Type> Bases)> Framework = new(Discover);

    /// <summary>
    /// Gets the controls of the project's WPF NT that XAML creates in WPF's namespace, ordered by category and name:
    /// the ones <see cref="IsOffered"/> accepts, one per name (the name is what XAML resolves).
    /// </summary>
    public static IReadOnlyList<Type> FrameworkControls => Framework.Value.Controls;

    /// <summary>
    /// Whether a type is a control the toolbox can offer: public, concrete, not generic, not nested and creatable by
    /// XAML (a public parameterless constructor); a <see cref="FrameworkElement"/> or, with
    /// <paramref name="inlines"/>, an <see cref="Inline"/> (it drops into text). Not a root (a <see cref="Window"/> or
    /// <see cref="Page"/>), not a host of a native window (<see cref="System.Windows.Interop.HwndHost"/>: it cannot
    /// run in the designer), not a popup (it has a <c>PlacementTarget</c>: a ContextMenu, a ToolTip: a control that opens in a
    /// popup of its own is a property value, not a child; a Popup is a child), and not hidden from designers (<c>[Browsable(false)]</c>,
    /// <c>[EditorBrowsable(Never)]</c>, <c>[DesignTimeVisible(false)]</c>, <c>[ToolboxItem(false)]</c>).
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

            return !typeof(Window).IsAssignableFrom(type)
                && !typeof(Page).IsAssignableFrom(type)
                && !typeof(System.Windows.Interop.HwndHost).IsAssignableFrom(type)
                && !(typeof(Control).IsAssignableFrom(type) && type.GetProperty("PlacementTarget", Instance) is not null)
                && !IsHidden(type);
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or FileLoadException or BadImageFormatException or AmbiguousMatchException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether an offered WPF NT control is in the toolbox without Choose Items, which offers the rest. Not listed: a
    /// building block of other controls (a type of a <c>Primitives</c> namespace); a part a control makes for itself
    /// (an item container type a control styles through a <see cref="StyleTypedPropertyAttribute"/>: a ListBoxItem, a
    /// TabItem, a MenuItem); a template's plumbing (by the WPF convention, a <c>...Presenter</c> or
    /// <c>...Placeholder</c>); fixed-document content (a type of a <c>Documents</c> namespace that is not an inline);
    /// a general base class (three or more types of its assembly derive from it directly: Control, ContentControl,
    /// ItemsControl, Decorator).
    /// </summary>
    public static bool IsListed(Type type) =>
        type.Namespace?.EndsWith(".Primitives", StringComparison.Ordinal) != true
        && !(type.Namespace?.EndsWith(".Documents", StringComparison.Ordinal) == true && !IsInline(type))
        && !type.Name.EndsWith("Presenter", StringComparison.Ordinal)
        && !type.Name.EndsWith("Placeholder", StringComparison.Ordinal)
        && !Framework.Value.Parts.Contains(type)
        && !Framework.Value.Bases.Contains(type);

    /// <summary>Whether an element drops into text (an <see cref="Inline"/>: a Hyperlink, a Run).</summary>
    public static bool IsInline(Type type) => typeof(Inline).IsAssignableFrom(type);

    /// <summary>
    /// The toolbox category of a control: its <c>[Category]</c>; else, for a type of another library than WPF's own
    /// assemblies, the library (its title, else its name); else its kind: text (inlines and text elements), items
    /// (items controls), containers (panels, decorators, headered and scrolling content), shapes, documents (document
    /// viewers and editors), controls, or other elements.
    /// </summary>
    public static string CategoryOf(Type type)
    {
        if (AttributeString(type, "CategoryAttribute") is { } category)
        {
            return category;
        }

        if (!Core.Contains(type.Assembly))
        {
            return LibraryOf(type.Assembly);
        }

        return KindOf(type);
    }

    /// <summary>The order of a category among the toolbox's: the kinds first, then the libraries by name.</summary>
    public static int RankOf(string category) => Array.IndexOf(Kinds, category) is int i and >= 0 ? i : Kinds.Length;

    /// <summary>
    /// How a control dropped without a size is sized: an inline is not placed; a control that shows one value or one
    /// line of input (a <see cref="System.Windows.Controls.Primitives.RangeBase"/>, a text entry: a control with a
    /// <c>PART_ContentHost</c> template part, a drop-down: an items control with a Popup template part, a menu bar)
    /// has no length of its own and gets a one-line box (upright when its Orientation defaults to Vertical); an element that only arranges, frames or draws what it is given
    /// (a panel, a decorator, a shape, an items control, headered or scrolling content, a document viewer, an element
    /// that is neither a control nor text) gets a box; a control or a text element keeps its natural size
    /// (<c>auto</c>: its template's and its initializers', as Visual Studio drops controls). A control whose
    /// initializers set its size or alignment (a GridSplitter) keeps them, and in a Grid goes into the cell under the
    /// drop point (DesignCommands).
    /// </summary>
    public static (double Width, double Height, string? Sizing) SizeOf(Type type) =>
        IsInline(type) ? (0, 0, null) : IsLine(type) ? (IsVertical(type) ? (24, 120, null) : (120, 24, null)) : HasOwnSize(type) ? (120, 40, "auto") : (120, 100, null);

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

    // A control of one value or one line: a range, a text entry, a drop-down, a menu bar.
    private static bool IsLine(Type type) =>
        typeof(Control).IsAssignableFrom(type) && !IsDocumentHost(type)
        && (typeof(System.Windows.Controls.Primitives.RangeBase).IsAssignableFrom(type)
            || typeof(System.Windows.Controls.Primitives.MenuBase).IsAssignableFrom(type)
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
        || typeof(ScrollViewer).IsAssignableFrom(type);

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

    private static string LibraryOf(Assembly assembly)
    {
        try
        {
            if (assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title is { Length: > 0 } title)
            {
                return title;
            }
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or CustomAttributeFormatException)
        {
        }

        return assembly.GetName().Name ?? "Controls";
    }

    // Designer metadata that hides a type (read by name, so any assembly's attributes count).
    private static bool IsHidden(Type type)
    {
        foreach (CustomAttributeData a in type.GetCustomAttributesData())
        {
            object? value = a.ConstructorArguments.Count == 1 ? a.ConstructorArguments[0].Value : null;
            bool hidden = a.AttributeType.Name switch
            {
                "BrowsableAttribute" or "DesignTimeVisibleAttribute" => value is false,
                "ToolboxItemAttribute" => value is false,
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

    // The types a control styles through a [StyleTypedProperty] that are not the control's own kind (its item
    // containers): FrameworkElement's FocusVisualStyle (a Control) does not make Control a part.
    private static IEnumerable<Type> PartsOf(Type type)
    {
        IEnumerable<StyleTypedPropertyAttribute> attributes;
        try
        {
            attributes = [.. type.GetCustomAttributes<StyleTypedPropertyAttribute>(inherit: false)];
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or CustomAttributeFormatException)
        {
            yield break;
        }

        foreach (StyleTypedPropertyAttribute attribute in attributes)
        {
            if (attribute.StyleTargetType is { } target && !target.IsAssignableFrom(type) && !type.IsAssignableFrom(target))
            {
                yield return target;
            }
        }
    }

    // The WPF NT assemblies that map CLR namespaces into WPF's XAML namespace, from the folder WPF NT is loaded from (the
    // project's package, or the server's own build), their offered controls in those namespaces, the parts their types
    // style and the general base classes among them.
    private static (Type[] Controls, HashSet<Type> Parts, HashSet<Type> Bases) Discover()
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
        var parts = new HashSet<Type>();
        var bases = new HashSet<Type>();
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

            parts.UnionWith(types.SelectMany(PartsOf));
            bases.UnionWith(types.Where(t => t.IsClass).Select(t => t.BaseType).OfType<Type>().Where(b => b.Assembly == assembly)
                .GroupBy(b => b).Where(g => g.Count() >= 3).Select(g => g.Key));
            foreach (Type type in types.Where(t => t.Namespace is { } ns && namespaces.Contains(ns) && IsOffered(t)))
            {
                byName.TryAdd(type.Name, type);
            }
        }

        Type[] controls = [.. byName.Values.OrderBy(t => RankOf(CategoryOf(t))).ThenBy(CategoryOf, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal)];
        return (controls, parts, bases);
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
