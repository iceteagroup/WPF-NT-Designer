// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Editing;

/// <summary>
/// The image files an image source property can point at (Phase 9e): under the project folder when the document is
/// in it, else under the document's folder; bin, obj and hidden folders are skipped. Paths are relative to the
/// document, as WPF resolves a relative image source against the XAML file.
/// </summary>
internal static class ProjectImages
{
    public const int Limit = 500;
    public const long ThumbnailLimit = 128 * 1024;

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
    };

    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", "artifacts" };

    public static ProjectImagesResult List(string documentPath, string? projectPath)
    {
        string documentDir = Path.GetDirectoryName(Path.GetFullPath(documentPath))!;
        string? projectDir = projectPath is null ? null : Path.GetDirectoryName(Path.GetFullPath(projectPath));
        string root = projectDir is not null && IsUnder(documentDir, projectDir) ? projectDir : documentDir;
        var images = new List<AssetInfo>();
        bool truncated = false;
        foreach (string file in Files(root))
        {
            if (images.Count == Limit)
            {
                truncated = true;
                break;
            }

            var info = new FileInfo(file);
            string? folder = Path.GetDirectoryName(Path.GetRelativePath(root, file));
            images.Add(new AssetInfo
            {
                Path = Path.GetRelativePath(documentDir, file).Replace('\\', '/'),
                Name = info.Name,
                Folder = (folder ?? string.Empty).Replace('\\', '/'),
                Size = info.Length,
                Thumbnail = info.Length <= ThumbnailLimit ? $"data:{Types[info.Extension]};base64,{Convert.ToBase64String(File.ReadAllBytes(file))}" : null,
            });
        }

        return new ProjectImagesResult
        {
            Images = [.. images.OrderBy(i => i.Folder, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)],
            Truncated = truncated,
        };
    }

    private static IEnumerable<string> Files(string dir)
    {
        IEnumerable<string> files;
        IEnumerable<string> dirs;
        try
        {
            files = Directory.EnumerateFiles(dir).Where(f => Types.ContainsKey(Path.GetExtension(f))).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            dirs = Directory.EnumerateDirectories(dir)
                .Where(d => !Skipped.Contains(Path.GetFileName(d)) && !Path.GetFileName(d).StartsWith('.')
                    && !new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint))
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (string f in files)
        {
            yield return f;
        }

        foreach (string d in dirs)
        {
            foreach (string f in Files(d))
            {
                yield return f;
            }
        }
    }

    private static bool IsUnder(string path, string dir)
    {
        string relative = Path.GetRelativePath(dir, path);
        return relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }
}
