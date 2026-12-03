// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using WpfNT.Designer.Server.Editing;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>Phase 16p: the artboard preferences file (<c>designer.json</c>) when the file system does not cooperate.</summary>
public sealed class ArtboardPreferencesTests : IDisposable
{
    private readonly string settings = Directory.CreateTempSubdirectory("designer-settings-").FullName;
    private readonly string dir = Directory.CreateTempSubdirectory("designer-artboard-").FullName;

    private string FilePath => Path.Combine(settings, "designer.json");

    public void Dispose()
    {
        foreach (string d in new[] { settings, dir })
        {
            try
            {
                Directory.Delete(d, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    // A file that cannot be read is never overwritten by a change: the other projects' choices survive.
    [Fact]
    public void AChangeWhileTheFileCannotBeReadFailsAndLosesNothing()
    {
        var preferences = new ArtboardPreferences(settings);
        string a = Path.Combine(dir, "A.csproj");
        string b = Path.Combine(dir, "B.csproj");
        preferences.SetProjectCodeDisabled(a, true);
        preferences.SetArtboardBackground(ArtboardPreferences.Checkerboard);
        string before = File.ReadAllText(FilePath);

        // Another process holds the file without sharing it (on Unix too: .NET locks the file).
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => File.ReadAllText(FilePath)); // the precondition: reading it does fail
            Assert.False(preferences.ProjectCodeDisabled(a)); // reading gives the defaults
            Assert.Throws<ArtboardPreferencesException>(() => preferences.SetProjectCodeDisabled(b, true));
        }

        Assert.Equal(before, File.ReadAllText(FilePath));
        Assert.True(preferences.ProjectCodeDisabled(a));
        Assert.False(preferences.ProjectCodeDisabled(b));
        Assert.Equal(ArtboardPreferences.Checkerboard, preferences.ArtboardBackground);
        Assert.Empty(Directory.GetFiles(settings, "*.tmp"));
    }

    // Two servers on one folder changing preferences at the same moment: every change is kept.
    [Fact]
    public void ConcurrentChangesFromTwoServersAreAllKept()
    {
        ArtboardPreferences[] servers = [new ArtboardPreferences(settings), new ArtboardPreferences(settings)];
        const int Projects = 40;
        Parallel.For(0, Projects, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
            servers[i % servers.Length].SetProjectCodeDisabled(Path.Combine(dir, $"P{i}.csproj"), true));

        Assert.Empty(Directory.GetFiles(settings, "*.tmp"));
        using JsonDocument file = JsonDocument.Parse(File.ReadAllText(FilePath));
        Assert.Equal(Projects, file.RootElement.GetProperty("projectCodeDisabled").GetArrayLength());
        Assert.All(Enumerable.Range(0, Projects), i => Assert.True(servers[0].ProjectCodeDisabled(Path.Combine(dir, $"P{i}.csproj"))));
    }
}
