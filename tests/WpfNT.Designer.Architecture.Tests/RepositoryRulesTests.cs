// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Text.RegularExpressions;

namespace WpfNT.Designer.Architecture.Tests;

/// <summary>
/// Working rules that can be checked mechanically. Each failure lists the offending files.
/// </summary>
public sealed partial class RepositoryRulesTests
{
    private static readonly string RepoRoot = typeof(RepositoryRulesTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "RepoRoot").Value!;

    private const string Header = "// Copyright (c) Ice Tea Group LLC.\n// Licensed under the MIT license.\n";

    [Fact]
    public void LicenseIsMit()
    {
        string license = File.ReadAllText(Path.Combine(RepoRoot, "LICENSE"));
        Assert.StartsWith("The MIT License (MIT)", license, StringComparison.Ordinal);
    }

    [Fact]
    public void RepoRootIsFound()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot, "WpfNT.Designer.slnx")), $"RepoRoot '{RepoRoot}' is wrong.");
    }

    [Fact]
    public void DesignerSourcesHaveNoPInvoke()
    {
        // "Never introduce P/Invoke, Win32 calls ... in the designer core."
        string[] offenders = SourceFiles("src")
            .Where(f => PInvokePattern().IsMatch(File.ReadAllText(f)))
            .Select(Relative)
            .ToArray();
        Assert.True(offenders.Length == 0, "P/Invoke found in: " + string.Join(", ", offenders));
    }

    [Fact]
    public void NoProjectUsesTheWindowsDesktopSdk()
    {
        // No System.Windows.Forms / PresentationFramework from the stock runtime packs: WPF comes from WPF NT only.
        string[] offenders = ProjectFiles()
            .Where(f => WindowsDesktopPattern().IsMatch(File.ReadAllText(f)))
            .Select(Relative)
            .ToArray();
        Assert.True(offenders.Length == 0, "WindowsDesktop reference in: " + string.Join(", ", offenders));
    }

    [Fact]
    public void SourceFilesHaveCopyrightHeader()
    {
        string[] offenders = SourceFiles("src").Concat(SourceFiles("tests"))
            .Where(f => !File.ReadAllText(f).ReplaceLineEndings("\n").StartsWith(Header, StringComparison.Ordinal))
            .Select(Relative)
            .ToArray();
        Assert.True(offenders.Length == 0, "Missing copyright/license header: " + string.Join(", ", offenders));
    }

    private static IEnumerable<string> SourceFiles(string folder) =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot, folder), "*.cs", SearchOption.AllDirectories).Where(IsSource);

    private static IEnumerable<string> ProjectFiles() =>
        new[] { "src", "tests" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(RepoRoot, d), "*.csproj", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(RepoRoot, "Directory.*.props"))
            .Concat(Directory.EnumerateFiles(RepoRoot, "Directory.*.targets"));

    private static bool IsSource(string path)
    {
        string p = path.Replace('\\', '/');
        return !p.Contains("/obj/", StringComparison.Ordinal) && !p.Contains("/bin/", StringComparison.Ordinal);
    }

    private static string Relative(string path) => Path.GetRelativePath(RepoRoot, path).Replace('\\', '/');

    [GeneratedRegex(@"\[\s*(DllImport|LibraryImport)\b|\bstatic\s+extern\b|\bNativeLibrary\.")]
    private static partial Regex PInvokePattern();

    [GeneratedRegex(@"<UseWPF>\s*true|<UseWindowsForms>\s*true|Microsoft\.WindowsDesktop\.App|net\d+\.\d+-windows", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsDesktopPattern();
}
