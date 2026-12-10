// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;

namespace WpfNT.Designer.ProjectSystem;

/// <summary>The part of <see cref="DesignTimeBuild"/> that uses MSBuild types.</summary>
internal static class MSBuildDesignTimeBuild
{
    // ResolveReferences fills ReferenceCopyLocalPaths (package, reference and project-reference runtime files)
    // without compiling; these are the properties the SDK and IDEs use for design-time builds.
    private static readonly string[] Targets = ["ResolveReferences"];

    public static DesignTimeBuildResult Build(string projectPath, string configuration)
    {
        var globalProperties = new Dictionary<string, string>
        {
            ["Configuration"] = configuration,
            ["DesignTimeBuild"] = "true",
            ["BuildingProject"] = "false",
            ["SkipCompilerExecution"] = "true",
            ["ProvideCommandLineArgs"] = "true",

            // Class libraries do not copy NuGet package assemblies to their output by default, so without this
            // ReferenceCopyLocalPaths would lack the package dependencies the surface host must load.
            ["CopyLocalLockFileAssemblies"] = "true",
        };

        var errors = new ErrorLogger();
        using var collection = new ProjectCollection(globalProperties);
        ProjectInstance instance;
        try
        {
            Project evaluated = collection.LoadProject(projectPath);

            // Several target frameworks: the design-time build is the one of the framework the designer loads.
            string targets = evaluated.GetPropertyValue("TargetFrameworks");
            if (string.IsNullOrEmpty(evaluated.GetPropertyValue("TargetFramework")) && !string.IsNullOrWhiteSpace(targets))
            {
                string chosen = TargetFrameworks.Choose(targets.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                var inner = new Dictionary<string, string>(globalProperties) { ["TargetFramework"] = chosen };
                evaluated = collection.LoadProject(projectPath, inner, toolsVersion: null);
            }

            instance = evaluated.CreateProjectInstance();
        }
        catch (Microsoft.Build.Exceptions.InvalidProjectFileException e)
        {
            return new DesignTimeBuildResult(null, [e.Message]);
        }

        BuildResult result = BuildManager.DefaultBuildManager.Build(
            new BuildParameters(collection) { Loggers = [errors], DisableInProcNode = false, EnableNodeReuse = false },
            new BuildRequestData(instance, Targets));
        if (result.OverallResult != BuildResultCode.Success)
        {
            return new DesignTimeBuildResult(null, errors.Errors.Count > 0 ? errors.Errors : ["The design-time build failed."]);
        }

        string targetPath = instance.GetPropertyValue("TargetPath");
        if (string.IsNullOrEmpty(targetPath))
        {
            return new DesignTimeBuildResult(null, ["The project has no TargetPath; only SDK-style .NET projects are supported."]);
        }

        string identifier = instance.GetPropertyValue("TargetFrameworkIdentifier");
        string[] copyLocal = SelectForThisPlatform(instance.GetItems("ReferenceCopyLocalPaths")
            .Select(i => (Path: i.GetMetadataValue("FullPath"), SubDirectory: i.GetMetadataValue("DestinationSubDirectory")))
            .Where(i => i.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)));
        var project = new ProjectInfo
        {
            ProjectPath = projectPath,
            TargetPath = targetPath,
            AssemblyName = instance.GetPropertyValue("AssemblyName"),
            TargetFramework = instance.GetPropertyValue("TargetFramework"),
            TargetFrameworkIdentifier = identifier,
            // A .NET Framework build is loaded on the designer's .NET: its packages' .NET builds, not their .NET Framework ones.
            CopyLocalPaths = string.Equals(identifier, ".NETFramework", StringComparison.OrdinalIgnoreCase)
                ? NetFrameworkAssets.PreferDotNetBuilds(copyLocal)
                : copyLocal,
            ApplicationDefinition = instance.GetItems("ApplicationDefinition").Select(i => i.GetMetadataValue("FullPath")).FirstOrDefault(),
        };
        return new DesignTimeBuildResult(project, []);
    }

    /// <summary>
    /// Keeps the files a portable app would load on this machine: the plain ones, plus the runtime-specific ones
    /// (<c>runtimes/&lt;rid&gt;/lib/...</c>) for the best-matching runtime identifier, listed last so they win.
    /// Files for other platforms are dropped, so a wrong-architecture copy can never be loaded.
    /// </summary>
    internal static string[] SelectForThisPlatform(IEnumerable<(string Path, string SubDirectory)> items)
    {
        string[] fallbacks = RuntimeFallbacks(System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier);
        var plain = new List<string>();
        var specific = new Dictionary<string, (int Rank, string Path)>(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, string subDirectory) in items)
        {
            string sub = subDirectory.Replace('\\', '/');
            if (!sub.StartsWith("runtimes/", StringComparison.OrdinalIgnoreCase))
            {
                plain.Add(path);
                continue;
            }

            string rid = sub["runtimes/".Length..].Split('/')[0];
            int rank = Array.IndexOf(fallbacks, rid.ToLowerInvariant());
            if (rank < 0)
            {
                continue;
            }

            string name = System.IO.Path.GetFileName(path);
            if (!specific.TryGetValue(name, out var best) || rank < best.Rank)
            {
                specific[name] = (rank, path);
            }
        }

        return [.. plain.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), .. specific.Values.Select(v => v.Path).Order(StringComparer.Ordinal)];
    }

    // linux-x64 → linux-x64, linux, unix; win-arm64 → win-arm64, win; osx-arm64 → osx-arm64, osx, unix.
    private static string[] RuntimeFallbacks(string rid)
    {
        rid = rid.ToLowerInvariant();
        string os = rid.Split('-')[0];
        return os == "win" ? [rid, "win"] : [rid, os, "unix"];
    }

    private sealed class ErrorLogger : ILogger
    {
        public List<string> Errors { get; } = [];

        public LoggerVerbosity Verbosity { get; set; } = LoggerVerbosity.Quiet;

        public string? Parameters { get; set; }

        public void Initialize(IEventSource eventSource) =>
            eventSource.ErrorRaised += (_, e) => Errors.Add($"{e.File}({e.LineNumber},{e.ColumnNumber}): {e.Code}: {e.Message}");

        public void Shutdown()
        {
        }
    }
}
