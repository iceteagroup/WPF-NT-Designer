// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.ProjectSystem;

/// <summary>What the designer needs to load a project's code, read by a design-time build.</summary>
public sealed record ProjectInfo
{
    /// <summary>Gets the project file.</summary>
    public required string ProjectPath { get; init; }

    /// <summary>Gets the project's output assembly (it exists only after the project was built).</summary>
    public required string TargetPath { get; init; }

    /// <summary>Gets the project's assembly name.</summary>
    public required string AssemblyName { get; init; }

    /// <summary>Gets the target framework.</summary>
    public required string TargetFramework { get; init; }

    /// <summary>Gets the runtime files the project copies to its output (references, packages, project references).</summary>
    public required IReadOnlyList<string> CopyLocalPaths { get; init; }

    /// <summary>Gets the application definition (App.xaml), whose resources every document can use, if any.</summary>
    public string? ApplicationDefinition { get; init; }
}

/// <summary>The result of a design-time build: the project information, or the errors that prevented it.</summary>
/// <param name="Project">The project information, when the build succeeded.</param>
/// <param name="Errors">Errors for people (MSBuild messages, never file contents).</param>
public sealed record DesignTimeBuildResult(ProjectInfo? Project, IReadOnlyList<string> Errors);
