// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// The toolbox icon of a project control (Phase 9e), as a <c>data:</c> URI:
/// <list type="number">
/// <item>its <c>[ToolboxBitmap]</c> (System.Drawing's attribute, read by name, so any assembly that defines it counts,
/// and inherited as in WinForms): <c>(typeof(T))</c> is the embedded <c>T.bmp</c> (or .png, .ico) next to <c>T</c>,
/// <c>(typeof(T), "name")</c> the embedded <c>name</c> in <c>T</c>'s namespace, <c>("file")</c> an image file;</item>
/// <item>Visual Studio's convention: an embedded <c>Namespace.Type.Icon.png</c> (or .svg, .bmp, .ico) in the control's
/// assembly or one of its design assemblies;</item>
/// <item>none: the toolbox draws its generic icon.</item>
/// </list>
/// </summary>
internal static class ToolboxIcons
{
    private const string AttributeName = "System.Drawing.ToolboxBitmapAttribute";
    private const int MaxBytes = 256 * 1024;

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon",
        [".svg"] = "image/svg+xml",
        [".gif"] = "image/gif",
        [".jpg"] = "image/jpeg",
    };

    public static string? For(Type type, IEnumerable<Assembly> designAssemblies)
    {
        try
        {
            return FromAttribute(type) ?? FromConvention(type, [type.Assembly, .. designAssemblies]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or TypeLoadException or FileNotFoundException or NotSupportedException or CustomAttributeFormatException)
        {
            return null;
        }
    }

    private static string? FromAttribute(Type type)
    {
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            CustomAttributeData? a = t.GetCustomAttributesData().FirstOrDefault(d => d.AttributeType.FullName == AttributeName);
            if (a is null)
            {
                continue;
            }

            IList<CustomAttributeTypedArgument> args = a.ConstructorArguments;
            if (args is [{ Value: string file }])
            {
                return File.Exists(file) ? Uri(Path.GetExtension(file), File.ReadAllBytes(file)) : null;
            }

            if (args.Count >= 1 && args[0].Value is Type owner)
            {
                string[] names = args.Count >= 2 && args[1].Value is string name ? [name] : [$"{owner.Name}.bmp", $"{owner.Name}.png", $"{owner.Name}.ico"];
                foreach (string candidate in names)
                {
                    if (Resource(owner.Assembly, $"{owner.Namespace}.{candidate}", candidate) is { } found)
                    {
                        return found;
                    }
                }
            }

            return null;
        }

        return null;
    }

    private static string? FromConvention(Type type, IEnumerable<Assembly> assemblies)
    {
        foreach (Assembly assembly in assemblies)
        {
            foreach (string ext in (string[])[".svg", ".png", ".bmp", ".ico"])
            {
                if (Resource(assembly, $"{type.FullName}.Icon{ext}", $"{type.Name}.Icon{ext}") is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }

    // The exact manifest name, else a resource whose name ends with ".suffix" (SDK projects prefix the root
    // namespace and folders).
    private static string? Resource(Assembly assembly, string exact, string suffix)
    {
        string[] names = assembly.GetManifestResourceNames();
        string? name = names.FirstOrDefault(n => n == exact)
            ?? names.FirstOrDefault(n => n.Equals(exact, StringComparison.OrdinalIgnoreCase))
            ?? names.FirstOrDefault(n => n.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase) || n.Equals(suffix, StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            return null;
        }

        using Stream? stream = assembly.GetManifestResourceStream(name);
        if (stream is null || stream.Length > MaxBytes)
        {
            return null;
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return Uri(Path.GetExtension(name), memory.ToArray());
    }

    private static string? Uri(string extension, byte[] bytes) =>
        Types.TryGetValue(extension, out string? mime) && bytes.Length <= MaxBytes ? $"data:{mime};base64,{Convert.ToBase64String(bytes)}" : null;
}
