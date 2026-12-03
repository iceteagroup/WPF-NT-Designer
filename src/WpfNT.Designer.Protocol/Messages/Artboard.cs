// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>
/// Restarts the surface host and loads the document again (Phase 16p): Visual Studio's "Reload designer". Every open
/// document of the server is reloaded with it; the clients get new frames and diagnostics.
/// </summary>
[RpcMethod("document/reload", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record DocumentReloadParams
{
    /// <summary>Gets the document.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Reads the artboard menu's preferences (Phase 16p).</summary>
[RpcMethod("artboard/preferences", RpcMessageKind.Request, Result = typeof(ArtboardPreferencesResult))]
public sealed record ArtboardPreferencesParams
{
}

/// <summary>Result of <c>artboard/preferences</c>.</summary>
public sealed record ArtboardPreferencesResult
{
    /// <summary>Gets the artboard background, kept per user: <c>plain</c> (the theme's) or <c>checkerboard</c> (transparency).</summary>
    public required string ArtboardBackground { get; init; }

    /// <summary>Gets a value indicating whether effects (drop shadows, blurs) are drawn on the surface, kept per user.</summary>
    public required bool EffectsEnabled { get; init; }

    /// <summary>
    /// Gets a value indicating whether the project's code is disabled (kept per project): project controls show as
    /// placeholders with their name and none of the project's code runs.
    /// </summary>
    public required bool ProjectCodeDisabled { get; init; }

    /// <summary>Gets a value indicating whether the server has a project, whose code can be disabled.</summary>
    public required bool HasProject { get; init; }
}

/// <summary>
/// Changes artboard preferences (Phase 16p); omitted values are unchanged. Disabling or enabling the project's code
/// restarts the surface host, as <c>document/reload</c> does. Every session is told with
/// <c>artboard/preferencesChanged</c>.
/// </summary>
[RpcMethod("artboard/setPreferences", RpcMessageKind.Request, Result = typeof(EmptyResult))]
public sealed record SetArtboardPreferencesParams
{
    /// <summary>Gets the artboard background: <c>plain</c> or <c>checkerboard</c>.</summary>
    public string? ArtboardBackground { get; init; }

    /// <summary>Gets a value indicating whether effects are drawn on the surface.</summary>
    public bool? EffectsEnabled { get; init; }

    /// <summary>Gets a value indicating whether the project's code is disabled.</summary>
    public bool? ProjectCodeDisabled { get; init; }
}

/// <summary>The artboard preferences changed (from any page or IDE of the server): the new values.</summary>
[RpcMethod("artboard/preferencesChanged", RpcMessageKind.ServerNotification)]
public sealed record ArtboardPreferencesChangedParams
{
    /// <summary>Gets the artboard background.</summary>
    public required string ArtboardBackground { get; init; }

    /// <summary>Gets a value indicating whether effects are drawn on the surface.</summary>
    public required bool EffectsEnabled { get; init; }

    /// <summary>Gets a value indicating whether the project's code is disabled.</summary>
    public required bool ProjectCodeDisabled { get; init; }

    /// <summary>Gets a value indicating whether the server has a project.</summary>
    public required bool HasProject { get; init; }
}
