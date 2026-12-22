// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WpfNT.Designer.Server.Hosting;

/// <summary>
/// The WPF NT of the project being designed. The designer ships no WPF NT (Directory.Build.targets): the published
/// server loads the assemblies of the project's IceTeaGroup.WPF-NT package (its lib/net10.0 folder in the NuGet package
/// folder), found from the project's restore (a PackageReference), else its MSBuild SDK reference
/// (<c>Sdk="IceTeaGroup.WPF-NT/1.0.0"</c>, or global.json's msbuild-sdks), restoring the project once when the package
/// is not there yet. The surface host processes the server starts get the folder through
/// <see cref="EnvironmentVariable"/>. This is installed first thing (Program), before any code uses WPF NT. A server
/// started from its build folder (the designer's own build and tests) has a WPF NT there and never asks.
/// </summary>
internal static partial class ProjectFramework
{
    /// <summary>The variable that gives a surface host process its server's WPF NT folder.</summary>
    public const string EnvironmentVariable = "WPFNT_DESIGNER_FRAMEWORK";

    /// <summary>The variable that gives a surface host process its server's SystemDrawing-NT folder.</summary>
    public const string DrawingEnvironmentVariable = "WPFNT_DESIGNER_DRAWING";

    private const string PackageId = "IceTeaGroup.WPF-NT";

    private static string? folder;

    /// <summary>The folder WPF NT is loaded from, or null (none found, or the server has its own).</summary>
    public static string? Folder => folder;

    /// <summary>Whether WPF NT can be loaded: the server has it (its build folder), or the project's was found.</summary>
    public static bool HasWpfNt => File.Exists(Path.Combine(AppContext.BaseDirectory, "PresentationFramework.dll")) || folder is not null;

    /// <summary>Resolves WPF NT for this process: the server's surface host's folder, else <paramref name="project"/>'s.</summary>
    public static void Install(string? project)
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "PresentationFramework.dll")))
        {
            return;
        }

        folder = Environment.GetEnvironmentVariable(EnvironmentVariable) is { Length: > 0 } given && Directory.Exists(given)
            ? given
            : project is not null && File.Exists(project) ? Find(Path.GetFullPath(project)) : null;
        if (folder is null)
        {
            return;
        }

        Environment.SetEnvironmentVariable(EnvironmentVariable, folder);
        // WPF NT's own assemblies, then SystemDrawing-NT's (System.Drawing.Managed): a package of its own that the
        // WPF NT package depends on.
        string? drawing = Environment.GetEnvironmentVariable(DrawingEnvironmentVariable) is { Length: > 0 } givenDrawing && Directory.Exists(givenDrawing)
            ? givenDrawing
            : FindDrawing(folder, project is not null && File.Exists(project) ? Path.GetFullPath(project) : null);
        if (drawing is not null)
        {
            Environment.SetEnvironmentVariable(DrawingEnvironmentVariable, drawing);
        }

        string[] folders = drawing is not null ? [folder, drawing] : [folder];
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            name.Name is { } n && folders.Select(f => Path.Combine(f, n + ".dll")).FirstOrDefault(File.Exists) is { } path ? context.LoadFromAssemblyPath(path) : null;
    }

    private const string DrawingPackageId = "IceTeaGroup.SystemDrawing-NT";

    /// <summary>
    /// The lib/net10.0 folder of the SystemDrawing-NT package the project uses: the version its restore chose (the WPF NT
    /// SDK references the newest one, so it can be newer than the one the WPF NT package names), else the version the WPF
    /// NT package names; when neither is there, the project is restored once.
    /// </summary>
    /// <param name="wpfNt">The folder of the WPF NT assemblies.</param>
    /// <param name="project">The project file, or null.</param>
    internal static string? FindDrawing(string wpfNt, string? project)
    {
        if (project is null)
        {
            return DrawingFolder(wpfNt);
        }

        string assets = Path.Combine(Path.GetDirectoryName(project)!, "obj", "project.assets.json");
        if (RestoredDrawing(assets) is { } restored)
        {
            return restored;
        }

        if (DrawingFolder(wpfNt) is { } named)
        {
            return named;
        }

        Restore(project);
        return RestoredDrawing(assets);
    }

    private static string? RestoredDrawing(string assets) =>
        FromAssets(assets, DrawingPackageId) is { } drawing && Directory.Exists(drawing) ? drawing : null;

    /// <summary>
    /// The lib/net10.0 folder of the SystemDrawing-NT package the WPF NT package in <paramref name="wpfNt"/> depends on
    /// (the version its nuspec names, in the same package folder), or null when it is not there.
    /// </summary>
    internal static string? DrawingFolder(string wpfNt)
    {
        try
        {
            // lib/net10.0 or arm64/: the package's own folder, with its nuspec, is at most two levels up.
            for (DirectoryInfo? package = new(wpfNt); package is not null; package = package.Parent)
            {
                string nuspec = Path.Combine(package.FullName, PackageId.ToLowerInvariant() + ".nuspec");
                if (!File.Exists(nuspec))
                {
                    continue;
                }

                if (DrawingDependency().Match(File.ReadAllText(nuspec)) is not { Success: true } dependency || package.Parent?.Parent is not { } root)
                {
                    return null;
                }

                string drawing = Path.Combine(root.FullName, DrawingPackageId.ToLowerInvariant(), dependency.Groups[1].Value.ToLowerInvariant(), "lib", "net10.0");
                return Directory.Exists(drawing) ? drawing : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>
    /// The assemblies of the project's WPF NT package for this processor (lib/net10.0, or arm64/ on an arm64 runtime),
    /// restoring the project once if the package is missing.
    /// </summary>
    internal static string? Find(string project)
    {
        if (Locate(project) is { } found && Directory.Exists(found))
        {
            return ForProcessor(found);
        }

        Restore(project);
        return Locate(project) is { } restored && Directory.Exists(restored) ? ForProcessor(restored) : null;
    }

    // The package's lib/net10.0 assemblies are x64; its arm64 ones are in arm64/ (as the SDK references them).
    private static string ForProcessor(string lib) =>
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64
        && Path.GetFullPath(Path.Combine(lib, "..", "..", "arm64")) is var arm64 && File.Exists(Path.Combine(arm64, "PresentationFramework.dll"))
            ? arm64
            : lib;

    /// <summary>Where the project's WPF NT package's assemblies are (the folder may not exist yet), or null.</summary>
    internal static string? Locate(string project)
    {
        string directory = Path.GetDirectoryName(project)!;
        if (FromAssets(Path.Combine(directory, "obj", "project.assets.json")) is { } restored)
        {
            return restored;
        }

        return SdkVersion(project) is { } version ? Path.Combine(PackageRoot(), PackageId.ToLowerInvariant(), version.ToLowerInvariant(), "lib", "net10.0") : null;
    }

    /// <summary>A package's lib/net10.0 folder (WPF NT's by default) from a restore's assets file, or null.</summary>
    internal static string? FromAssets(string assets, string packageId = PackageId)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(assets));
            JsonElement root = document.RootElement;
            string? packages = root.GetProperty("packageFolders").EnumerateObject().Select(p => p.Name).FirstOrDefault();
            foreach (JsonProperty library in root.GetProperty("libraries").EnumerateObject())
            {
                if (packages is not null && library.Name.StartsWith(packageId + "/", StringComparison.OrdinalIgnoreCase) && library.Value.TryGetProperty("path", out JsonElement path))
                {
                    return Path.GetFullPath(Path.Combine(packages, path.GetString()!, "lib", "net10.0"));
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
        }

        return null;
    }

    /// <summary>The version of the MSBuild SDK reference to the package: the project's Sdk attribute, else a global.json above it.</summary>
    internal static string? SdkVersion(string project)
    {
        try
        {
            if (SdkAttribute().Match(File.ReadAllText(project)) is { Success: true } attribute)
            {
                return attribute.Groups[1].Value;
            }

            for (DirectoryInfo? directory = new FileInfo(project).Directory; directory is not null; directory = directory.Parent)
            {
                string globalJson = Path.Combine(directory.FullName, "global.json");
                if (File.Exists(globalJson))
                {
                    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(globalJson), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (document.RootElement.TryGetProperty("msbuild-sdks", out JsonElement sdks))
                    {
                        foreach (JsonProperty sdk in sdks.EnumerateObject())
                        {
                            if (sdk.Name.Equals(PackageId, StringComparison.OrdinalIgnoreCase))
                            {
                                return sdk.Value.GetString();
                            }
                        }
                    }

                    break; // the nearest global.json is the one MSBuild uses
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return null;
    }

    // The NuGet package folder: NUGET_PACKAGES, else ~/.nuget/packages.
    private static string PackageRoot() =>
        Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } packages
            ? packages
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    private static void Restore(string project)
    {
        try
        {
            using Process? restore = Process.Start(new ProcessStartInfo("dotnet", ["restore", project, "-nologo", "-v:q"])
            {
                WorkingDirectory = Path.GetDirectoryName(project)!,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (restore is null)
            {
                return;
            }

            // Drained so a full pipe cannot stop it.
            restore.OutputDataReceived += (_, _) => { };
            restore.ErrorDataReceived += (_, _) => { };
            restore.BeginOutputReadLine();
            restore.BeginErrorReadLine();
            if (!restore.WaitForExit(TimeSpan.FromMinutes(5)))
            {
                restore.Kill(entireProcessTree: true);
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }

    [GeneratedRegex(@"<dependency\s+id=""IceTeaGroup\.SystemDrawing-NT""\s+version=""\[?([^""\],]+)", RegexOptions.IgnoreCase)]
    private static partial Regex DrawingDependency();

    [GeneratedRegex(@"Sdk\s*=\s*[""']IceTeaGroup\.WPF-NT/([^""'/;]+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex SdkAttribute();
}
