// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Runtime.Loader;
using WpfNT.Designer.Model;
using WpfNT.Designer.Core.Hosting;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// The project's code inside a surface host process. Files are shadow-copied first, so the IDE can rebuild the
/// project while the designer shows it; WPF NT itself is the host's, never one of the project's copies, so there is
/// one WPF in the process: the project's package in a published host, which ships none (Hosting/ProjectFramework); the
/// host's folder in the designer's own build and tests. The process is restarted on every rebuild, which is what
/// frees the old code (WPF's static type caches would keep a collectible context alive).
/// </summary>
internal sealed class ProjectAssemblies : IDisposable
{
    private readonly string shadowDirectory;
    private readonly Dictionary<string, string> files = new(WpfNT.Designer.Serialization.Xaml.PathRules.Comparer);

    private ProjectAssemblies(string shadowDirectory, Assembly main)
    {
        this.shadowDirectory = shadowDirectory;
        Main = main;
    }

    /// <summary>Gets the shadow copies of the design assemblies found for the project's assemblies.</summary>
    public IReadOnlyList<string> DesignAssemblyPaths { get; private init; } = [];

    /// <summary>Gets the project's main assembly.</summary>
    public Assembly Main { get; }

    /// <summary>Shadow-copies and loads the project.</summary>
    public static ProjectAssemblies Load(HostProjectManifest manifest)
    {
        string shadow = Directory.CreateTempSubdirectory("wpfnt-designer-shadow-").FullName;
        var hostAssemblies = new HashSet<string>(
            AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa
                ? tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(p => Path.GetFileNameWithoutExtension(p))
                : [],
            StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
        {
            hostAssemblies.Add(Path.GetFileNameWithoutExtension(file));
        }

        // A published host has no WPF NT of its own: the one it loads (the project's package, Hosting/ProjectFramework)
        // is the host's, as is whatever is loaded already.
        if (Hosting.ProjectFramework.Folder is { } framework)
        {
            foreach (string file in Directory.EnumerateFiles(framework, "*.dll"))
            {
                hostAssemblies.Add(Path.GetFileNameWithoutExtension(file));
            }
        }

        foreach (Assembly assembly in AssemblyLoadContext.Default.Assemblies)
        {
            if (assembly.GetName().Name is { } loadedName)
            {
                hostAssemblies.Add(loadedName);
            }
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fromHost = new List<string>();
        foreach (string source in manifest.CopyLocalPaths.Append(manifest.TargetPath))
        {
            string name = Path.GetFileNameWithoutExtension(source);
            if (hostAssemblies.Contains(name) && source != manifest.TargetPath)
            {
                fromHost.Add(name);
                continue; // WPF NT and other designer assemblies: use the host's copy.
            }

            string target = Path.Combine(shadow, Path.GetFileName(source));
            File.Copy(source, target, overwrite: true);
            string pdb = Path.ChangeExtension(source, ".pdb");
            if (File.Exists(pdb))
            {
                File.Copy(pdb, Path.ChangeExtension(target, ".pdb"), overwrite: true);
            }

            map[name] = target;
        }

        // Design assemblies next to the project's assemblies or in their packages' design/ folders (Phase 6).
        var design = new List<string>();
        foreach (string source in DesignAssemblyLocator.Find(manifest.CopyLocalPaths.Append(manifest.TargetPath)))
        {
            string name = Path.GetFileNameWithoutExtension(source);
            if (map.ContainsKey(name))
            {
                design.Add(map[name]);
                continue;
            }

            string target = Path.Combine(shadow, Path.GetFileName(source));
            File.Copy(source, target, overwrite: true);
            map[name] = target;
            design.Add(target);
        }

        AssemblyLoadContext.Default.Resolving += (context, name) =>
            name.Name is { } n && map.TryGetValue(n, out string? path) ? context.LoadFromAssemblyPath(path) : null;

        Assembly main = AssemblyLoadContext.Default.LoadFromAssemblyPath(map[Path.GetFileNameWithoutExtension(manifest.TargetPath)]);

        // XAML resolves clr-namespace assemblies among the loaded ones, so load the project's references up front
        // (a reference used only from XAML, like a control library, is otherwise never loaded).
        foreach ((string name, string path) in map)
        {
            if (!design.Contains(path) && name != main.GetName().Name)
            {
                try
                {
                    AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
                }
                catch (BadImageFormatException)
                {
                    // Native or reference-only files: not loadable, and not needed by XAML.
                }
            }
        }

        // The same for the references the host's copy stands for: a library that maps its controls into WPF's own
        // namespace (WpfNt.Modern's XmlnsDefinition for SegmentedButton, Avatar) is found only when it is loaded.
        foreach (string name in fromHost)
        {
            try
            {
                AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(name));
            }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                // A platform or native file the host does not carry as an assembly: not needed by XAML.
            }
        }

        var loaded = new ProjectAssemblies(shadow, main) { DesignAssemblyPaths = design };
        foreach ((string key, string value) in map)
        {
            loaded.files[key] = value;
        }

        return loaded;
    }

    /// <summary>
    /// Whether a type is the document's own class: its x:Class by full name; in a Visual Basic project, whose x:Class
    /// leaves the root namespace out, the one type named as it under some namespace when none has its exact name.
    /// </summary>
    private static bool IsOwnClass(Type type, string? xClass, Type[] types)
    {
        if (xClass is null || type.FullName is not { } fullName)
        {
            return false;
        }

        if (fullName == xClass)
        {
            return true;
        }

        // VB names ignore case (x:Class="mainwindow" names VbApp.MainWindow); a C# x:Class matches exactly above.
        return fullName.EndsWith("." + xClass, StringComparison.OrdinalIgnoreCase) && !types.Any(t => t.FullName == xClass)
            && types.Count(t => t.FullName?.EndsWith("." + xClass, StringComparison.OrdinalIgnoreCase) == true) == 1;
    }

    /// <summary>
    /// The project's own controls for the toolbox: the main assembly's types the toolbox offers
    /// (<see cref="Editing.ToolboxRules.IsOffered"/>), except the document's own class.
    /// </summary>
    public HostToolboxType[] ToolboxTypes(string? exceptClass)
    {
        Type[] types;
        try
        {
            types = Main.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = [.. e.Types.OfType<Type>()];
        }

        AssemblyName name = Main.GetName();
        string assembly = name.Name ?? string.Empty;
        string? file = string.IsNullOrEmpty(Main.Location) ? null : Path.GetFileName(Main.Location);
        return [.. types
            .Where(t => Editing.ToolboxRules.IsOffered(t, inlines: false) && !IsOwnClass(t, exceptClass, types))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => new HostToolboxType(assembly, t.FullName!, VersionOf(Main), file, DescriptionOf(t), ToolboxIcons.For(t, DesignAssemblies())))];
    }

    /// <summary>
    /// The controls of the project's referenced assemblies (its NuGet packages and the projects it references), in the
    /// toolbox and Choose Items (Phase 16o): the types the toolbox offers (<see cref="Editing.ToolboxRules.IsOffered"/>).
    /// The main assembly's own controls are in the toolbox anyway; design assemblies are not references.
    /// </summary>
    public HostToolboxType[] ReferencedToolboxTypes()
    {
        var result = new List<HostToolboxType>();
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || assembly == Main || string.IsNullOrEmpty(assembly.Location)
                || DesignAssemblyPaths.Contains(assembly.Location, WpfNT.Designer.Serialization.Xaml.PathRules.Comparer)
                || !files.Values.Contains(assembly.Location, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            Type[] types;
            try
            {
                types = assembly.GetExportedTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.OfType<Type>()];
            }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or TypeLoadException)
            {
                continue; // A reference whose own references are missing offers nothing.
            }

            AssemblyName name = assembly.GetName();
            result.AddRange(types
                .Where(t => Editing.ToolboxRules.IsOffered(t, inlines: false))
                .Select(t => new HostToolboxType(name.Name ?? string.Empty, t.FullName!, VersionOf(assembly), Path.GetFileName(assembly.Location), DescriptionOf(t), ToolboxIcons.For(t, DesignAssemblies()))));
        }

        return [.. result.OrderBy(t => t.Assembly, StringComparer.Ordinal).ThenBy(t => t.FullName, StringComparer.Ordinal)];
    }

    // The design assemblies already loaded for the project (the feature host loads them at start).
    private IEnumerable<Assembly> DesignAssemblies() =>
        AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && DesignAssemblyPaths.Contains(a.Location, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The version a toolbox item shows for its assembly: the product version (<c>[AssemblyInformationalVersion]</c>,
    /// without its <c>+</c> build metadata), which is the package's version (WPF NT's assemblies carry it; the WPF
    /// assemblies keep upstream's 10.0.0.0 assembly version), else the assembly version.
    /// </summary>
    internal static string? VersionOf(Assembly assembly)
    {
        string? product = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(product))
        {
            int metadata = product.IndexOf('+', StringComparison.Ordinal);
            return metadata > 0 ? product[..metadata] : product;
        }

        return assembly.GetName().Version?.ToString();
    }

    /// <summary>
    /// The project's data types (Phase 9d): public classes that are not elements, applications, attributes,
    /// exceptions or delegates, for a design-time data context.
    /// </summary>
    public HostToolboxType[] DataTypes()
    {
        Type[] types;
        try
        {
            types = Main.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = [.. e.Types.OfType<Type>()];
        }

        AssemblyName name = Main.GetName();
        string assembly = name.Name ?? string.Empty;
        return [.. types
            .Where(t => t is { IsClass: true, IsGenericTypeDefinition: false, IsNested: false }
                && !(t.IsAbstract && t.IsSealed)
                && !typeof(System.Windows.UIElement).IsAssignableFrom(t)
                && !typeof(System.Windows.Application).IsAssignableFrom(t)
                && !typeof(System.Windows.ResourceDictionary).IsAssignableFrom(t)
                && !typeof(Attribute).IsAssignableFrom(t)
                && !typeof(Exception).IsAssignableFrom(t)
                && !typeof(Delegate).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => new HostToolboxType(assembly, t.FullName!, VersionOf(Main), null, DescriptionOf(t)))];
    }

    /// <summary>
    /// The project's own types an editor can create as a new item (Phase 16e, Visual Studio's Select Object): public,
    /// concrete, non-generic classes of the main assembly with a public parameterless constructor (its controls and its
    /// data types), except windows, pages, the application, resource dictionaries, attributes, exceptions, delegates and
    /// the document's own class; by full name.
    /// </summary>
    public Type[] CreatableTypes(string? exceptClass)
    {
        Type[] types;
        try
        {
            types = Main.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = [.. e.Types.OfType<Type>()];
        }

        return [.. types
            .Where(t => t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false, IsNested: false }
                && !IsOwnClass(t, exceptClass, types)
                && !typeof(System.Windows.Window).IsAssignableFrom(t)
                && !typeof(System.Windows.Controls.Page).IsAssignableFrom(t)
                && !typeof(System.Windows.Application).IsAssignableFrom(t)
                && !typeof(System.Windows.ResourceDictionary).IsAssignableFrom(t)
                && !typeof(Attribute).IsAssignableFrom(t)
                && !typeof(Exception).IsAssignableFrom(t)
                && !typeof(Delegate).IsAssignableFrom(t)
                && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)];
    }

    // A [Description] on the control, by name so any DescriptionAttribute counts.
    private static string? DescriptionOf(Type type)
    {
        try
        {
            return type.GetCustomAttributesData()
                .Where(a => a.AttributeType.Name == "DescriptionAttribute" && a.ConstructorArguments.Count == 1)
                .Select(a => a.ConstructorArguments[0].Value as string)
                .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));
        }
        catch (Exception e) when (e is TypeLoadException or FileNotFoundException or CustomAttributeFormatException)
        {
            return null;
        }
    }

    /// <summary>Finds a public type by full name in the project's assemblies.</summary>
    public Type? FindType(string fullName)
    {
        Type? type = Main.GetType(fullName, throwOnError: false);
        if (type is not null)
        {
            return type;
        }

        foreach (string path in files.Values.Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                type = AssemblyLoadContext.Default.LoadFromAssemblyPath(path).GetType(fullName, throwOnError: false);
            }
            catch (BadImageFormatException)
            {
                continue;
            }

            if (type is not null)
            {
                return type;
            }
        }

        return null;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(shadowDirectory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Files can stay locked until the process exits (Windows); the OS temp cleanup removes them.
        }
    }
}
