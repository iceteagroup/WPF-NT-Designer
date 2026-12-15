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

    // Version 1 is frozen (as the MAUI NT designer's): PublicAPI.Shipped.txt is the 1.0 surface (the analyzers fail the
    // build on any public change not listed); PublicAPI.Unshipped.txt only adds to it, with a minor version above 0,
    // and the assembly version a design assembly binds to is 1.0.0.0 for
    // every 1.x. An addition must not break a design assembly built against 1.0: no abstract member (a derived class
    // would not implement it) and no member of a shipped interface (an implementation would not have it).
    [Fact]
    public void ThePublicApiIsFrozenAtVersionOne()
    {
        string folder = Path.Combine(RepoRoot, "src", "WpfNT.Designer.Extensibility");
        string[] unshipped = [.. File.ReadAllLines(Path.Combine(folder, "PublicAPI.Unshipped.txt")).Where(l => l.Trim().Length > 0)];
        Assert.Equal("#nullable enable", unshipped[0]);
        Assert.DoesNotContain(unshipped, l => l.StartsWith("*REMOVED*", StringComparison.Ordinal));
        string[] shipped = File.ReadAllLines(Path.Combine(folder, "PublicAPI.Shipped.txt"));
        Assert.Equal("#nullable enable", shipped[0]);
        Assert.True(shipped.Length > 200, "PublicAPI.Shipped.txt lists the frozen surface.");
        foreach (string type in new[] { "ModelItem", "AttributeTableBuilder", "AdornerProvider", "ContextMenuProvider", "ActionProvider", "DefaultInitializer", "PlacementAdapter", "ExtendedPropertyValueEditor", "CategoryEditor", "EditingContext" })
        {
            Assert.Contains(shipped, l => l.StartsWith("WpfNT.Designer.Extensibility.", StringComparison.Ordinal) && l.EndsWith("." + type, StringComparison.Ordinal));
        }

        // Breaking additions.
        Assert.DoesNotContain(unshipped, l => ApiModifiers().Match(l).Groups["modifiers"].Value.Split(' ').Contains("abstract"));
        string[] interfaces = [.. shipped.Where(l => ShippedInterface().IsMatch(l))];
        Assert.NotEmpty(interfaces);
        string[] interfaceAdditions = [.. unshipped.Where(l => interfaces.Any(i => ApiModifiers().Match(l).Groups["member"].Value.StartsWith(i + ".", StringComparison.Ordinal)))];
        Assert.True(interfaceAdditions.Length == 0, "Members added to shipped interfaces: " + string.Join(", ", interfaceAdditions));

        string project = File.ReadAllText(Path.Combine(folder, "WpfNT.Designer.Extensibility.csproj"));
        Assert.Contains("<AssemblyVersion>1.0.0.0</AssemblyVersion>", project, StringComparison.Ordinal);
        Match version = Regex.Match(project, "<Version>(1\\.\\d+\\.\\d+)</Version>");
        Assert.True(version.Success, "The package version is 1.x.y.");
        Assert.Contains($"<FileVersion>{version.Groups[1].Value}.0</FileVersion>", project, StringComparison.Ordinal);
        if (unshipped.Length > 1)
        {
            Assert.DoesNotMatch("<Version>1\\.0\\.\\d+</Version>", project);
        }
    }

    [Theory]
    [InlineData("abstract WpfNT.Designer.Extensibility.Model.ModelItem.Extra.get -> int", true, false)]
    [InlineData("static abstract WpfNT.Designer.Extensibility.Model.IThing.Create() -> void", true, false)]
    [InlineData("WpfNT.Designer.Extensibility.Metadata.IProvideAttributeTable.Extra.get -> int", false, true)]
    [InlineData("virtual WpfNT.Designer.Extensibility.Model.ModelProperty.Value.get -> object?", false, false)]
    [InlineData("WpfNT.Designer.Extensibility.Metadata.IProvideAttributeTableEx", false, false)]
    public void TheBreakingAdditionRulesReadPublicApiLines(string line, bool isAbstract, bool onShippedInterface)
    {
        Match m = ApiModifiers().Match(line);
        Assert.Equal(isAbstract, m.Groups["modifiers"].Value.Split(' ').Contains("abstract"));
        Assert.Equal(onShippedInterface, m.Groups["member"].Value.StartsWith("WpfNT.Designer.Extensibility.Metadata.IProvideAttributeTable.", StringComparison.Ordinal));
        Assert.Matches(ShippedInterface(), "WpfNT.Designer.Extensibility.Metadata.IProvideAttributeTable");
        Assert.DoesNotMatch(ShippedInterface(), "WpfNT.Designer.Extensibility.Model.ModelItem");
        Assert.DoesNotMatch(ShippedInterface(), "WpfNT.Designer.Extensibility.Metadata.IProvideAttributeTable.GetTable() -> int");
    }

    // The package is IceTeaGroup.WPF-NT.Designer.Extensibility (the names of the three NT designers' packages agree:
    // IceTeaGroup.WinForms-NT.Designer.Extensibility, IceTeaGroup.WPF-NT.Designer.Extensibility,
    // IceTeaGroup.MAUI-NT.Designer.Extensibility). It has no dependencies: WPF NT comes from the design assembly's control.
    [Fact]
    public void ThePackageIsWpfNtDesignerExtensibilityWithoutDependencies()
    {
        string project = File.ReadAllText(Path.Combine(RepoRoot, "src", "WpfNT.Designer.Extensibility", "WpfNT.Designer.Extensibility.csproj"));
        Assert.Contains("<IsPackable>true</IsPackable>", project, StringComparison.Ordinal);
        Assert.Contains("<PackageId>IceTeaGroup.WPF-NT.Designer.Extensibility</PackageId>", project, StringComparison.Ordinal);
        Assert.Matches(@"<ItemDefinitionGroup>\s*<ProjectReference>\s*<PrivateAssets>all</PrivateAssets>\s*</ProjectReference>\s*<PackageReference>\s*<PrivateAssets>all</PrivateAssets>", project);
    }

    [GeneratedRegex(@"^(?<modifiers>(?:(?:abstract|virtual|override|sealed|static|const|readonly|new) )*)(?<member>\S+)")]
    private static partial Regex ApiModifiers();

    // A type line of a shipped interface (I + upper-case letter), not one of its members.
    [GeneratedRegex(@"^WpfNT\.Designer\.Extensibility\.[\w.]*\.I[A-Z]\w*$")]
    private static partial Regex ShippedInterface();

    [GeneratedRegex("<ProjectReference Include=\"([^\"]+)\"")]
    private static partial Regex ProjectReference();

    [GeneratedRegex(@"^using (?:static )?(WpfNT\.Designer\.[\w.]+);", RegexOptions.Multiline)]
    private static partial Regex DesignerUsing();
}
