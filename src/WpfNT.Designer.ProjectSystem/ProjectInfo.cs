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

    /// <summary>
    /// Gets the target framework's identifier: <c>.NETCoreApp</c> for .NET, <c>.NETFramework</c> for .NET Framework
    /// (net48, built against WPF NT's .NET Framework build); empty when the evaluation has none.
    /// </summary>
    public string TargetFrameworkIdentifier { get; init; } = string.Empty;

    /// <summary>Gets whether the project is built for .NET Framework (net48 and the like).</summary>
    public bool IsNetFramework => string.Equals(TargetFrameworkIdentifier, ".NETFramework", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the runtime files the project copies to its output (references, packages, project references).</summary>
    public required IReadOnlyList<string> CopyLocalPaths { get; init; }

    /// <summary>Gets the application definition (App.xaml), whose resources every document can use, if any.</summary>
    public string? ApplicationDefinition { get; init; }
}

/// <summary>The result of a design-time build: the project information, or the errors that prevented it.</summary>
/// <param name="Project">The project information, when the build succeeded.</param>
/// <param name="Errors">Errors for people (MSBuild messages, never file contents).</param>
public sealed record DesignTimeBuildResult(ProjectInfo? Project, IReadOnlyList<string> Errors);
