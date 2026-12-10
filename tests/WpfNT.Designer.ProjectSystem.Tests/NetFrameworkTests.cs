// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;

namespace WpfNT.Designer.ProjectSystem.Tests;

/// <summary>.NET Framework 4.8 projects (samples/NetFrameworkControls): read by the design-time build for the designer's .NET.</summary>
public sealed class NetFrameworkTests
{
    private static readonly string RepoRoot = typeof(NetFrameworkTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepoRoot").Value!;

    [Fact]
    public async Task ANet48Project_IsReadWithItsPackagesDotNetBuilds()
    {
        string project = Path.Combine(RepoRoot, "samples", "NetFrameworkControls", "NetFrameworkControls.csproj");
        DesignTimeBuildResult result = await DesignTimeBuild.RunAsync(project, "Debug");
        Assert.True(result.Project is not null, string.Join("\n", result.Errors));
        ProjectInfo info = result.Project;
        Assert.Equal("net48", info.TargetFramework);
        Assert.True(info.IsNetFramework);
        Assert.Equal("NetFrameworkControls.dll", Path.GetFileName(info.TargetPath));
        Assert.Equal("App.xaml", Path.GetFileName(info.ApplicationDefinition));

        // WPF NT's net48 build is a runtime reference (the designer uses its own copy of those names).
        Assert.Contains(info.CopyLocalPaths, p => Path.GetFileName(p) == "PresentationFramework.dll");

        // Microsoft.Bcl.TimeProvider: the package's .NET build (which forwards TimeProvider to .NET), not lib/net462's.
        string timeProvider = Assert.Single(info.CopyLocalPaths, p => Path.GetFileName(p) == "Microsoft.Bcl.TimeProvider.dll");
        Assert.Equal("net8.0", Path.GetFileName(Path.GetDirectoryName(timeProvider)));
    }

    [Theory]
    [InlineData("net48", "net48")]
    [InlineData("net48;net10.0", "net10.0")]
    [InlineData("net10.0-android;net48", "net48")]
    [InlineData("net472;net48", "net472")]
    [InlineData("net10.0-android;net10.0-ios", "net10.0-android")]
    [InlineData("net11.0-windows;net48", "net11.0-windows")]
    public void TheDesignedTargetFramework_IsDotNet10_ElseDotNetFramework(string targets, string expected) =>
        Assert.Equal(expected, TargetFrameworks.Choose(targets.Split(';')));

    [Theory]
    [InlineData("net48", true)]
    [InlineData("net472", true)]
    [InlineData("net4.8", true)]
    [InlineData("net10.0", false)]
    [InlineData("netstandard2.0", false)]
    [InlineData("net8.0-windows", false)]
    public void NetFrameworkMonikers(string moniker, bool expected) => Assert.Equal(expected, TargetFrameworks.IsNetFramework(moniker));

    [Fact]
    public void APackagesNetFrameworkFile_GivesWayToItsDotNetBuild_OrToDotNet()
    {
        string root = Directory.CreateTempSubdirectory("designer-netfx-").FullName;
        try
        {
            string a = Write(root, "a/1.0.0/lib/net462/A.dll");
            Write(root, "a/1.0.0/lib/netstandard2.0/A.dll");
            string aNet = Write(root, "a/1.0.0/lib/net8.0/A.dll");
            string b = Write(root, "b/1.0.0/lib/net461/B.dll");
            Write(root, "b/1.0.0/lib/netcoreapp2.0/_._");
            string c = Write(root, "c/1.0.0/lib/net45/C.dll");
            string d = Write(root, "d/1.0.0/lib/net462/D.dll");
            string dStandard = Write(root, "d/1.0.0/lib/netstandard2.1/D.dll");
            string plain = Write(root, "out/E.dll");

            Assert.Equal([aNet, c, dStandard, plain], NetFrameworkAssets.PreferDotNetBuilds([a, b, c, d, plain]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string Write(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
        return path;
    }
}
