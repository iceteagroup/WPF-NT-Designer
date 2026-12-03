// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Text.RegularExpressions;

namespace WpfNT.Designer.Architecture.Tests;

/// <summary>
/// "Every built-in designer and editor uses only that public API" ("Extensibility and
/// per-control designers"): the built-in design assembly may reference no designer project but the public API, and
/// the public API grants nobody access to its internals.
/// </summary>
public sealed partial class ExtensibilityRulesTests
{
    private static readonly string RepoRoot = typeof(ExtensibilityRulesTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "RepoRoot").Value!;

    [Fact]
    public void BuiltInDesignersReferenceOnlyThePublicApi()
    {
        string project = File.ReadAllText(Path.Combine(RepoRoot, "src", "WpfNT.Designer.Design", "WpfNT.Designer.Design.csproj"));
        string[] references = [.. ProjectReference().Matches(project).Select(m => Path.GetFileNameWithoutExtension(m.Groups[1].Value))];
        Assert.Equal(["WpfNT.Designer.Extensibility"], references);
        Assert.DoesNotContain("PackageReference", project, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInDesignersUseNoDesignerNamespaceButThePublicApi()
    {
        string[] offenders = [.. Directory.EnumerateFiles(Path.Combine(RepoRoot, "src", "WpfNT.Designer.Design"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => DesignerUsing().Matches(File.ReadAllText(f)).Any(m => !m.Groups[1].Value.StartsWith("WpfNT.Designer.Extensibility", StringComparison.Ordinal) && !m.Groups[1].Value.StartsWith("WpfNT.Designer.Design", StringComparison.Ordinal)))
            .Select(f => Path.GetRelativePath(RepoRoot, f))];
        Assert.True(offenders.Length == 0, "Designer internals used in: " + string.Join(", ", offenders));
    }

    [Fact]
    public void ThePublicApiHasNoFriendAssemblies()
    {
        string[] offenders = [.. Directory.EnumerateFiles(Path.Combine(RepoRoot, "src", "WpfNT.Designer.Extensibility"), "*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".csproj", StringComparison.Ordinal)) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("InternalsVisibleTo", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(RepoRoot, f))];
        Assert.True(offenders.Length == 0, "InternalsVisibleTo in the public API: " + string.Join(", ", offenders));
    }

    [Fact]
    public void ThePublicApiIsTrackedByTheAnalyzers()
    {
        string project = File.ReadAllText(Path.Combine(RepoRoot, "src", "WpfNT.Designer.Extensibility", "WpfNT.Designer.Extensibility.csproj"));
        Assert.Contains("Microsoft.CodeAnalysis.PublicApiAnalyzers", project, StringComparison.Ordinal);
        Assert.Contains("PublicAPI.Shipped.txt", project, StringComparison.Ordinal);
        Assert.Contains("PublicAPI.Unshipped.txt", project, StringComparison.Ordinal);
        Assert.Contains("<GenerateDocumentationFile>true</GenerateDocumentationFile>", project, StringComparison.Ordinal);
    }

    [GeneratedRegex("<ProjectReference Include=\"([^\"]+)\"")]
    private static partial Regex ProjectReference();

    [GeneratedRegex(@"^using (?:static )?(WpfNT\.Designer\.[\w.]+);", RegexOptions.Multiline)]
    private static partial Regex DesignerUsing();
}
