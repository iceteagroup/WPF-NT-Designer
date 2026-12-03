// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;

namespace WpfNT.Designer.ProjectSystem.Tests;

public sealed class DesignTimeBuildTests
{
    private static readonly string RepoRoot = typeof(DesignTimeBuildTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepoRoot").Value!;

    [Fact]
    public async Task ReadsTargetPathAndRuntimeReferences()
    {
        string project = Path.Combine(RepoRoot, "samples", "CustomControls", "CustomControls.csproj");
        DesignTimeBuildResult result = await DesignTimeBuild.RunAsync(project, "Debug");
        Assert.True(result.Project is not null, string.Join("\n", result.Errors));
        ProjectInfo info = result.Project;
        Assert.Equal("CustomControls", info.AssemblyName);
        Assert.Equal("net10.0", info.TargetFramework);
        Assert.Equal("CustomControls.dll", Path.GetFileName(info.TargetPath));
        Assert.Contains("Debug", info.TargetPath, StringComparison.Ordinal);

        Assert.Equal("App.xaml", Path.GetFileName(info.ApplicationDefinition));

        // WPF NT is a runtime reference of the project (from the package or a local prebuilt).
        Assert.Contains(info.CopyLocalPaths, p => Path.GetFileName(p) == "PresentationFramework.dll");
    }

    /// <summary>a Visual Basic project (.vbproj) is read the same way.</summary>
    [Fact]
    public async Task ReadsAVisualBasicProject()
    {
        string project = Path.Combine(RepoRoot, "samples", "VbApp", "VbApp.vbproj");
        DesignTimeBuildResult result = await DesignTimeBuild.RunAsync(project, "Debug");
        Assert.True(result.Project is not null, string.Join("\n", result.Errors));
        ProjectInfo info = result.Project;
        Assert.Equal("VbApp", info.AssemblyName);
        Assert.Equal("VbApp.dll", Path.GetFileName(info.TargetPath));
        Assert.Equal("Application.xaml", Path.GetFileName(info.ApplicationDefinition));
        Assert.Contains(info.CopyLocalPaths, p => Path.GetFileName(p) == "PresentationFramework.dll");
    }

    [Fact]
    public void RuntimeSpecificFilesAreChosenForThisPlatform()
    {
        string rid = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
        string other = rid.StartsWith("win", StringComparison.Ordinal) ? "linux-x64" : "win-x64";
        string[] selected = MSBuildDesignTimeBuild.SelectForThisPlatform(
        [
            ("/p/lib/A.dll", string.Empty),
            ("/p/runtimes/" + other + "/lib/net10.0/A.dll", "runtimes/" + other + "/lib/net10.0/"),
            ("/p/runtimes/" + rid + "/lib/net10.0/A.dll", "runtimes/" + rid + "/lib/net10.0/"),
            ("/p/lib/B.dll", string.Empty),
        ]);
        Assert.Equal(["/p/lib/A.dll", "/p/lib/B.dll", "/p/runtimes/" + rid + "/lib/net10.0/A.dll"], selected);
    }

    [Fact]
    public async Task MissingProjectIsAnError()
    {
        DesignTimeBuildResult result = await DesignTimeBuild.RunAsync("/no/such/project.csproj");
        Assert.Null(result.Project);
        Assert.Contains("does not exist", Assert.Single(result.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BrokenProjectReportsMSBuildErrors()
    {
        string dir = Directory.CreateTempSubdirectory("designer-broken-").FullName;
        try
        {
            string project = Path.Combine(dir, "Broken.csproj");
            await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><Import Project=\"missing.targets\" /></Project>");
            DesignTimeBuildResult result = await DesignTimeBuild.RunAsync(project);
            Assert.Null(result.Project);
            Assert.Contains("missing.targets", string.Join("\n", result.Errors), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
