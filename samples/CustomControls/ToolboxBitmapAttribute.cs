// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace System.Drawing;

/// <summary>
/// Stands in for System.Drawing's <c>ToolboxBitmapAttribute</c>, which this sample does not reference: the designer
/// reads the attribute by its full name, so a control library's own copy counts the same (Phase 9e).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
internal sealed class ToolboxBitmapAttribute : Attribute
{
    /// <summary>Initializes a new instance of the <see cref="ToolboxBitmapAttribute"/> class with an image file.</summary>
    public ToolboxBitmapAttribute(string imageFile) => ImageFile = imageFile;

    /// <summary>Initializes a new instance of the <see cref="ToolboxBitmapAttribute"/> class with the embedded <c>T.bmp</c>.</summary>
    public ToolboxBitmapAttribute(Type t) => Type = t;

    /// <summary>Initializes a new instance of the <see cref="ToolboxBitmapAttribute"/> class with an embedded image in <c>t</c>'s namespace.</summary>
    public ToolboxBitmapAttribute(Type t, string name)
    {
        Type = t;
        Name = name;
    }

    /// <summary>Gets the image file.</summary>
    public string? ImageFile { get; }

    /// <summary>Gets the type whose assembly and namespace hold the image.</summary>
    public Type? Type { get; }

    /// <summary>Gets the image's resource name.</summary>
    public string? Name { get; }
}
