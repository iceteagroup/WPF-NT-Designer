// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>
/// How file paths compare: Windows and macOS file systems ignore case by default, Linux's do not. Every path
/// check of the designer uses this one rule.
/// </summary>
public static class PathRules
{
    /// <summary>Gets the comparer of file paths for sets and dictionaries, by the same rule.</summary>
    public static StringComparer Comparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>Gets the comparison for file paths on this OS.</summary>
    public static StringComparison Comparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>Gets whether two paths name the same file (after making them full paths).</summary>
    /// <param name="a">A path.</param>
    /// <param name="b">Another path.</param>
    /// <returns>True when they are the same.</returns>
    public static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), Comparison);

    /// <summary>Gets a key for a path in settings: the full path, upper case where the OS ignores case.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The key.</returns>
    public static string Key(string path) => OperatingSystem.IsLinux() ? Path.GetFullPath(path) : Path.GetFullPath(path).ToUpperInvariant();
}
