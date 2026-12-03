// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Runtime.CompilerServices;

namespace WpfNT.Designer.ProjectSystem;

/// <summary>
/// Runs an MSBuild design-time build (no compilation) of an SDK-style project and reads its output path and the
/// runtime files it copies locally. Uses the installed SDK's MSBuild through <see cref="MSBuildRegistration"/>.
/// </summary>
public static class DesignTimeBuild
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Runs the design-time build.</summary>
    /// <param name="projectPath">The project file.</param>
    /// <param name="configuration">The configuration (Debug or Release).</param>
    /// <param name="cancellationToken">Cancels waiting for an earlier build.</param>
    /// <returns>The project information or the errors.</returns>
    public static async Task<DesignTimeBuildResult> RunAsync(string projectPath, string configuration = "Debug", CancellationToken cancellationToken = default)
    {
        if (!File.Exists(projectPath))
        {
            return new DesignTimeBuildResult(null, [$"The project '{projectPath}' does not exist."]);
        }

        MSBuildRegistration.EnsureRegistered();

        // MSBuild's BuildManager runs one build at a time per process.
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Build(Path.GetFullPath(projectPath), configuration), CancellationToken.None);
        }
        finally
        {
            Gate.Release();
        }
    }

    // Kept separate so no MSBuild type is loaded before MSBuildRegistration ran.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static DesignTimeBuildResult Build(string projectPath, string configuration) =>
        MSBuildDesignTimeBuild.Build(projectPath, configuration);
}
