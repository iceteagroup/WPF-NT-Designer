// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Editing;

/// <summary>
/// The toolbox: what the opened project uses (Phase 9c). The controls of its WPF NT (the WPF controls and WpfNt.Modern's,
/// discovered by <see cref="ToolboxRules"/>; no control is named here), its own controls, and those of its references
/// (its NuGet packages and the projects it references), each with the size a drop without a size gets and an icon id
/// the client draws. What a new control looks like comes from its default initializers (WpfNT.Designer.Design).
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

        /// <summary>Gets how a drop without a size sizes it: null (<see cref="Width"/> and <see cref="Height"/>) or "auto" (Phase 16o).</summary>
        public string? Sizing { get; init; }
    }

    /// <summary>Where a toolbox control comes from: its full type name, its assembly and version, and the source (WPF NT or the project).</summary>
    public sealed record Provenance(string FullName, string Assembly, string? Version, string Source);

    /// <summary>The source of the WPF NT controls.</summary>
    public const string BuiltInSource = "WPF NT";

    /// <summary>The prefix of the ids of WPF NT's controls: <c>wpf:Name</c>, the name XAML resolves in WPF's namespace.</summary>
    public const string WpfPrefix = "wpf:";

    /// <summary>The prefix of the ids of the project's controls and its references': <c>project:Assembly:Namespace.Type</c>.</summary>
    public const string ProjectPrefix = "project:";

    /// <summary>The category of the WPF NT controls added with Choose Items (Phase 16o).</summary>
    public const string ChosenCategory = "Chosen items";

    private static readonly Lazy<Dictionary<string, Type>> WpfByName = new(() =>
        ToolboxRules.FrameworkControls.ToDictionary(t => t.Name, StringComparer.Ordinal));

    private static readonly Lazy<Item[]> Listed = new(() =>
        [.. ToolboxRules.FrameworkControls.Select(t => WpfItem(t, ToolboxRules.CategoryOf(t)))]);

    /// <summary>
    /// Gets the WPF NT controls in the toolbox, discovered from the project's WPF NT (<see cref="ToolboxRules"/>): the
    /// WPF controls, and those of WpfNt.Modern and of any other assembly of the package that maps its controls into
    /// WPF's XAML namespace, that their <c>[ToolboxItem]</c> does not leave out.
    /// </summary>
    public static IReadOnlyList<Item> Items => Listed.Value;

    /// <summary>The WPF NT controls Choose Items offers (<see cref="ToolboxRules.IsOffered"/>), the listed ones included.</summary>
    public static IReadOnlyList<Type> WpfChoices => ToolboxRules.FrameworkControls;

    /// <summary>The type, assembly and version a WPF NT control comes from, or null when WPF NT has no such control.</summary>
    public static Provenance? BuiltInOrigin(string typeName) =>
        WpfByName.Value.TryGetValue(typeName, out Type? type) ? OriginOf(type, BuiltInSource) : null;

    /// <summary>Gets a value indicating whether an id is one of the WPF NT controls in the toolbox without Choose Items.</summary>
    public static bool IsBuiltIn(string id) => Items.Any(i => i.Id == id);

    /// <summary>
    /// Whether an id is in the toolbox without Choose Items: a listed WPF NT control, or a control of one of the
    /// project's references (<paramref name="referenced"/>: its NuGet packages and the projects it references).
    /// </summary>
    public static bool IsListedByDefault(string id, IEnumerable<HostToolboxType> referenced) =>
        IsBuiltIn(id) || referenced.Any(t => IdOf(t) == id);

    /// <summary>A WPF NT control (listed, or offered by Choose Items) or a project control by its id.</summary>
    public static Item? Find(string id)
    {
        if (Items.FirstOrDefault(i => i.Id == id) is { } builtIn)
        {
            return builtIn;
        }

        if (id.StartsWith(WpfPrefix, StringComparison.Ordinal))
        {
            return WpfByName.Value.TryGetValue(id[WpfPrefix.Length..], out Type? type) ? WpfItem(type, ChosenCategory) : null;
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

        return new HostTypeRef(item.TypeNamespace ?? ToolboxRules.Presentation, item.TypeName);
    }

    /// <summary>The project's controls as toolbox items (from the surface host).</summary>
    public static IEnumerable<Item> ProjectItems(IEnumerable<HostToolboxType> types) =>
        types.Select(t => new Item(IdOf(t), NameOf(t), "Project", t.FullName, 120, 40, "custom")
        {
            // A project control keeps its own size (its constructor's or its content's), as in Visual Studio.
            Sizing = "auto",
            Description = t.Description,
            IconUri = t.Icon,
            Origin = new Provenance(t.FullName, t.Assembly, t.Version, $"Project ({t.FileName ?? t.Assembly + ".dll"})"),
        });

    /// <summary>
    /// The controls of the project's references (its NuGet packages and the projects it references, from the surface
    /// host) as toolbox items: each in its library's category, keeping its own size as the project's do.
    /// </summary>
    public static IEnumerable<Item> ReferencedItems(IEnumerable<HostToolboxType> types) =>
        types.Select(t => new Item(IdOf(t), NameOf(t), t.Assembly, t.FullName, 120, 40, "custom")
        {
            Sizing = "auto",
            Description = t.Description,
            IconUri = t.Icon,
            Origin = new Provenance(t.FullName, t.Assembly, t.Version, $"Reference ({t.FileName ?? t.Assembly + ".dll"})"),
        });

    public static ToolboxListResult List(IEnumerable<Item> project) => List(project, new ToolboxSelection(), []);

    /// <summary>
    /// The toolbox of a project: the WPF NT controls it did not remove, its own controls, the controls of its references
    /// it did not remove, then the WPF NT controls it added with Choose Items.
    /// </summary>
    public static ToolboxListResult List(IEnumerable<Item> project, ToolboxSelection selection, IEnumerable<HostToolboxType> referenced) =>
        new() { Items = [.. Entries(project, selection, referenced).Select(Describe)] };

    /// <summary>The items of <see cref="List(IEnumerable{Item}, ToolboxSelection, IEnumerable{HostToolboxType})"/>, before they are described (XAML completion uses their types; Phase 16f).</summary>
    public static IEnumerable<Item> Entries(IEnumerable<Item> project, ToolboxSelection selection, IEnumerable<HostToolboxType> referenced)
    {
        Item[] own = [.. project];
        Item[] references = [.. ReferencedItems(referenced)
            .Where(i => !selection.Removed.Contains(i.Id) && !own.Any(o => o.Id == i.Id))
            .DistinctBy(i => i.Id)
            .OrderBy(i => i.Category, StringComparer.Ordinal)];

        // Choose Items adds WPF NT controls that are not listed; a control of a reference is listed while the project
        // references it (an older choice of one is that same item).
        Item[] chosen = [.. selection.Added.Distinct(StringComparer.Ordinal)
            .Where(id => id.StartsWith(WpfPrefix, StringComparison.Ordinal) && !IsBuiltIn(id))
            .Select(Find)
            .OfType<Item>()];
        return Items.Where(i => !selection.Removed.Contains(i.Id)).Concat(own).Concat(references).Concat(chosen);
    }

    /// <summary>What Choose Items offers: WPF NT's controls and those of the referenced assemblies, each with whether it is in the toolbox.</summary>
    public static ToolboxChooseResult Choices(ToolboxSelection selection, IEnumerable<HostToolboxType> referenced)
    {
        IEnumerable<Protocol.Messages.ToolboxChoice> wpf = WpfChoices.Select(t =>
        {
            string id = WpfPrefix + t.Name;
            AssemblyName name = t.Assembly.GetName();
            return new Protocol.Messages.ToolboxChoice
            {
                Id = id,
                DisplayName = t.Name,
                TypeName = t.FullName!,
                AssemblyName = name.Name ?? string.Empty,
                AssemblyVersion = SurfaceHost.ProjectAssemblies.VersionOf(t.Assembly),
                Chosen = IsBuiltIn(id) ? !selection.Removed.Contains(id) : selection.Added.Contains(id),
            };
        });
        IEnumerable<Protocol.Messages.ToolboxChoice> references = referenced.DistinctBy(IdOf).Select(t =>
        {
            string id = IdOf(t);
            return new Protocol.Messages.ToolboxChoice
            {
                Id = id,
                DisplayName = NameOf(t),
                TypeName = t.FullName,
                AssemblyName = t.Assembly,
                AssemblyVersion = t.Version,
                Chosen = !selection.Removed.Contains(id),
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
                    : (string.Empty, id.StartsWith(WpfPrefix, StringComparison.Ordinal) ? id[WpfPrefix.Length..] : id);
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

    private static string IdOf(HostToolboxType type) => $"{ProjectPrefix}{type.Assembly}:{type.FullName}";

    private static string NameOf(HostToolboxType type) => type.FullName[(type.FullName.LastIndexOf('.') + 1)..];

    // A WPF NT control as a toolbox item: its category, size, description and icon come from the type (ToolboxRules).
    private static Item WpfItem(Type type, string category)
    {
        (double width, double height, string? sizing) = ToolboxRules.SizeOf(type);
        return new Item(WpfPrefix + type.Name, type.Name, category, type.Name, width, height)
        {
            IsInline = ToolboxRules.IsInline(type),
            Sizing = sizing,
            Description = ToolboxRules.DescriptionOf(type),
            IconUri = SurfaceHost.ToolboxIcons.For(type, []),
            Origin = OriginOf(type, BuiltInSource),
        };
    }

    private static Provenance OriginOf(Type type, string source)
    {
        AssemblyName name = type.Assembly.GetName();
        return new Provenance(type.FullName!, name.Name ?? string.Empty, SurfaceHost.ProjectAssemblies.VersionOf(type.Assembly), source);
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
            Description = i.Description,
            TypeName = origin?.FullName,
            AssemblyName = origin?.Assembly,
            AssemblyVersion = origin?.Version,
            Source = origin?.Source,
        };
    }
}
