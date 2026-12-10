// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.RegularExpressions;

namespace WpfNT.Designer.ProjectSystem;

/// <summary>
/// The runtime files of a .NET Framework build (net48) as the designer's .NET loads them. A package's .NET Framework
/// assembly (<c>lib/net462/Microsoft.Bcl.TimeProvider.dll</c>) can define again types .NET has (System.TimeProvider), so
/// the package's .NET build is used instead (<c>lib/net8.0/</c>, which forwards them to .NET), or nothing when that build
/// is empty (<c>_._</c>: .NET itself has the assembly). Files outside a package's lib/ folder are kept.
/// </summary>
public static partial class NetFrameworkAssets
{
    /// <summary>The files to load: each package file of a .NET Framework lib/ folder replaced by the package's .NET build.</summary>
    /// <param name="paths">The project's runtime files (ReferenceCopyLocalPaths).</param>
    /// <returns>The files, in the same order, without the ones .NET has.</returns>
    public static string[] PreferDotNetBuilds(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (string path in paths)
        {
            if (DotNetBuildOf(path) is { } replacement)
            {
                if (replacement.Length > 0)
                {
                    result.Add(replacement);
                }
            }
            else
            {
                result.Add(path);
            }
        }

        return [.. result.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The .NET build of a package file in a .NET Framework lib/ folder: its path, an empty string when .NET has the
    /// assembly (the best .NET folder is empty), or null when the file is not such a file or the package has no .NET build
    /// of it.
    /// </summary>
    internal static string? DotNetBuildOf(string path)
    {
        string? folder = Path.GetDirectoryName(path);
        string? lib = folder is null ? null : Path.GetDirectoryName(folder);
        if (folder is null || lib is null || !string.Equals(Path.GetFileName(lib), "lib", StringComparison.OrdinalIgnoreCase)
            || !TargetFrameworks.IsNetFramework(Path.GetFileName(folder)) || !Directory.Exists(lib))
        {
            return null;
        }

        string? best = null;
        (int Rank, Version Version) bestKey = (-1, new Version());
        foreach (string candidate in Directory.EnumerateDirectories(lib))
        {
            if (FrameworkKey(Path.GetFileName(candidate)) is { } key && (key.Rank > bestKey.Rank || (key.Rank == bestKey.Rank && key.Version > bestKey.Version)))
            {
                (best, bestKey) = (candidate, key);
            }
        }

        if (best is null)
        {
            return null;
        }

        if (File.Exists(Path.Combine(best, "_._")))
        {
            return string.Empty;
        }

        string file = Path.Combine(best, Path.GetFileName(path));
        return File.Exists(file) ? file : null;
    }

    /// <summary>How well a lib/ folder suits the designer's .NET: 2 for .NET 5 or later (up to this one) and .NET Core, 1 for .NET Standard, null otherwise.</summary>
    private static (int Rank, Version Version)? FrameworkKey(string moniker)
    {
        Match match = LibMoniker().Match(moniker);
        if (!match.Success || !Version.TryParse(match.Groups["version"].Value, out Version? version))
        {
            return null;
        }

        string kind = match.Groups["kind"].Value.ToLowerInvariant();
        if (kind == "netstandard")
        {
            return (1, version);
        }

        // net5.0 and later (net10.0), or netcoreapp: not a .NET newer than the designer's.
        if ((kind == "net" && version.Major < 5) || version.Major > Environment.Version.Major)
        {
            return null;
        }

        return (2, version);
    }

    [GeneratedRegex(@"^(?<kind>net|netcoreapp|netstandard)(?<version>\d+\.\d+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LibMoniker();
}
