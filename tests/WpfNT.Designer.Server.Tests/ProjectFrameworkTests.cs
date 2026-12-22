// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using WpfNT.Designer.Server.Hosting;

namespace WpfNT.Designer.Server.Tests;

/// <summary>Where a published server finds the project's WPF NT and SystemDrawing-NT (Hosting/ProjectFramework).</summary>
public sealed class ProjectFrameworkTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("designer-project-framework-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    // The WPF NT SDK references the newest SystemDrawing-NT, so a restore can choose a newer one than the WPF NT package
    // names, which is then not on the machine.
    [Fact]
    public void SystemDrawingIsTheVersionTheProjectRestored()
    {
        string wpfNt = Package("iceteagroup.wpf-nt", "1.0.0");
        File.WriteAllText(Path.Combine(wpfNt, "..", "..", "iceteagroup.wpf-nt.nuspec"), """<package><dependency id="IceTeaGroup.SystemDrawing-NT" version="4.0.1" /></package>""");
        string newer = Package("iceteagroup.systemdrawing-nt", "4.0.2");
        string project = Project("iceteagroup.systemdrawing-nt/4.0.2");

        Assert.Null(ProjectFramework.DrawingFolder(wpfNt));
        Assert.Equal(newer, ProjectFramework.FindDrawing(wpfNt, project));

        // Also when the version the package names is there.
        string named = Package("iceteagroup.systemdrawing-nt", "4.0.1");
        Assert.Equal(newer, ProjectFramework.FindDrawing(wpfNt, project));

        // Without a restore, the version the package names.
        File.Delete(Path.Combine(folder, "App", "obj", "project.assets.json"));
        Assert.Equal(named, ProjectFramework.FindDrawing(wpfNt, project));
        Assert.Equal(named, ProjectFramework.FindDrawing(wpfNt, null));
    }

    private string Package(string id, string version) =>
        Directory.CreateDirectory(Path.Combine(folder, "packages", id, version, "lib", "net10.0")).FullName;

    private string Project(string drawing)
    {
        string obj = Directory.CreateDirectory(Path.Combine(folder, "App", "obj")).FullName;
        File.WriteAllText(Path.Combine(obj, "project.assets.json"), JsonSerializer.Serialize(new
        {
            libraries = new Dictionary<string, object> { ["IceTeaGroup.SystemDrawing-NT/" + drawing.Split('/')[1]] = new { path = drawing } },
            packageFolders = new Dictionary<string, object> { [Path.Combine(folder, "packages")] = new { } },
        }));
        string project = Path.Combine(folder, "App", "App.csproj");
        File.WriteAllText(project, "<Project />");
        return project;
    }
}
