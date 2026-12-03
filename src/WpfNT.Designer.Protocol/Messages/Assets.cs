// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Protocol.Messages;

/// <summary>An image file of the project, for an image source property (Phase 9e).</summary>
public sealed record AssetInfo
{
    /// <summary>Gets the path relative to the document, with forward slashes: what the property gets.</summary>
    public required string Path { get; init; }

    /// <summary>Gets the file name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the folder relative to the project (or document) folder, empty for its root.</summary>
    public required string Folder { get; init; }

    /// <summary>Gets the file size in bytes.</summary>
    public required long Size { get; init; }

    /// <summary>Gets a <c>data:</c> URI of the image for a thumbnail, for files up to 128 KB.</summary>
    public string? Thumbnail { get; init; }
}

/// <summary>
/// Lists the image files of the document's project (the project folder, else the document's folder, without
/// bin, obj and hidden folders), for the image source picker.
/// </summary>
[RpcMethod("project/images", RpcMessageKind.Request, Result = typeof(ProjectImagesResult))]
public sealed record ProjectImagesParams
{
    /// <summary>Gets the document the paths are relative to.</summary>
    public required int DocumentId { get; init; }
}

/// <summary>Result of <c>project/images</c>.</summary>
public sealed record ProjectImagesResult
{
    /// <summary>Gets the images, by folder and name.</summary>
    public required AssetInfo[] Images { get; init; }

    /// <summary>Gets a value indicating whether the list was cut at its limit (500 files).</summary>
    public required bool Truncated { get; init; }
}
