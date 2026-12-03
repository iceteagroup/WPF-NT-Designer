// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Model;

/// <summary>
/// Finds design assemblies for runtime assemblies (docs/EXTENSIBILITY.md): <c>Name.Design.dll</c> next to
/// <c>Name.dll</c>, or in a <c>design/</c> folder of the NuGet package the runtime assembly comes from
/// (<c>&lt;package&gt;/lib/&lt;tfm&gt;/Name.dll</c> → <c>&lt;package&gt;/design/Name.Design.dll</c>).
/// </summary>
public static class DesignAssemblyLocator
{
    /// <summary>Gets the design assemblies that exist for runtime assemblies, without duplicates.</summary>
    /// <param name="runtimeAssemblies">Paths of the runtime assemblies.</param>
    /// <returns>Paths of the design assemblies.</returns>
    public static IReadOnlyList<string> Find(IEnumerable<string> runtimeAssemblies)
    {
        ArgumentNullException.ThrowIfNull(runtimeAssemblies);
        var found = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string runtime in runtimeAssemblies)
        {
            string name = Path.GetFileNameWithoutExtension(runtime);
            if (name.EndsWith(".Design", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(Path.GetFullPath(runtime)) is not { } directory)
            {
                continue;
            }

            string file = $"{name}.Design.dll";
            IEnumerable<string> candidates = [Path.Combine(directory, file)];
            DirectoryInfo? lib = Directory.GetParent(directory);
            if (lib is { Name: "lib", Parent: { } package })
            {
                candidates = candidates.Append(Path.Combine(package.FullName, "design", file));
            }

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate) && names.Add(Path.GetFileName(candidate)))
                {
                    found.Add(candidate);
                    break;
                }
            }
        }

        return found;
    }
}
