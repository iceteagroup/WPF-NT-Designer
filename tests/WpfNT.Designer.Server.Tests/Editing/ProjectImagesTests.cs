// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Server.Editing;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 9e: the image files an image source can point at, relative to the document.</summary>
public sealed class ProjectImagesTests : IDisposable
{
    // A one-pixel PNG.
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");

    private readonly string dir = Directory.CreateTempSubdirectory("designer-images-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private void Write(string relative, byte[] bytes)
    {
        string path = Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public void ImagesOfTheProjectAreListedRelativeToTheDocumentWithoutBuildOutputOrHiddenFolders()
    {
        Write("App.csproj", []);
        Write("Views/Main.xaml", []);
        Write("logo.png", Png);
        Write("Images/icons/save.PNG", Png);
        Write("Images/photo.jpg", new byte[ProjectImages.ThumbnailLimit + 1]);
        Write("Images/readme.txt", []);
        Write("bin/Debug/copy.png", Png);
        Write("obj/x.png", Png);
        Write(".vs/y.png", Png);

        ProjectImagesResult result = ProjectImages.List(Path.Combine(dir, "Views", "Main.xaml"), Path.Combine(dir, "App.csproj"));
        Assert.Equal(["../logo.png", "../Images/photo.jpg", "../Images/icons/save.PNG"], result.Images.Select(i => i.Path));
        Assert.Equal(["", "Images", "Images/icons"], result.Images.Select(i => i.Folder));
        Assert.StartsWith("data:image/png;base64,iVBOR", result.Images[0].Thumbnail, StringComparison.Ordinal);
        Assert.Null(result.Images[1].Thumbnail);
        Assert.False(result.Truncated);
    }

    [Fact]
    public void WithoutAProjectTheDocumentsFolderIsListed()
    {
        Write("Views/Main.xaml", []);
        Write("Views/Assets/a.gif", Png);
        Write("outside.png", Png);

        ProjectImagesResult result = ProjectImages.List(Path.Combine(dir, "Views", "Main.xaml"), null);
        Assert.Equal(["Assets/a.gif"], result.Images.Select(i => i.Path));

        // A project elsewhere does not widen the list beyond the document's folder.
        ProjectImagesResult other = ProjectImages.List(Path.Combine(dir, "Views", "Main.xaml"), Path.Combine(Path.GetTempPath(), "Other", "Other.csproj"));
        Assert.Equal(["Assets/a.gif"], other.Images.Select(i => i.Path));
    }
}
