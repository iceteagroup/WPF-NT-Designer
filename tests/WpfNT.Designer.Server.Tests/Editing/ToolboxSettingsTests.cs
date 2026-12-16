// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using Microsoft.Extensions.Logging;
using WpfNT.Designer.Server.Editing;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 16o: the Choose Items settings file (<c>toolbox.json</c>) when the file system does not cooperate:
/// a file that cannot be read, servers saving at the same moment, a folder that cannot be written, a stored choice
/// that is no longer offered, and the default folder.
/// </summary>
public sealed class ToolboxSettingsTests : IDisposable
{
    private const string View = """
        <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                Width="400" Height="300">
        </Canvas>
        """;

    private readonly string settings = Directory.CreateTempSubdirectory("designer-settings-").FullName;
    private readonly string dir = Directory.CreateTempSubdirectory("designer-toolbox-settings-").FullName;

    private string FilePath => Path.Combine(settings, "toolbox.json");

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

    [Fact]
    public void AFileThatCannotBeReadGivesNoChoiceInsteadOfFailing()
    {
        var log = new CapturingLogger();
        var toolbox = new ToolboxSettings(settings, log);
        toolbox.Change(ToolboxSettings.NoProject, ["project:Lib:Lib.Dial"], ["wpf:Button"], Toolbox.IsBuiltIn);
        Assert.Equal(["project:Lib:Lib.Dial"], toolbox.For(ToolboxSettings.NoProject).Added);

        // Another process holds the file without sharing it (on Unix too: .NET locks the file).
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => File.ReadAllText(FilePath)); // the precondition: reading it does fail
            ToolboxSelection selection = toolbox.For(ToolboxSettings.NoProject);
            Assert.Empty(selection.Added);
            Assert.Empty(selection.Removed);
        }

        // One warning that says where and why, never what the file holds.
        (LogLevel level, string message) = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains(settings, message, StringComparison.Ordinal);
        Assert.Contains("IOException", message, StringComparison.Ordinal);
        Assert.DoesNotContain("wpf:", message, StringComparison.Ordinal);

        // Nothing was lost: the file reads again once it is released.
        Assert.Equal(["project:Lib:Lib.Dial"], toolbox.For(ToolboxSettings.NoProject).Added);
    }

    [Fact]
    public async Task TheToolboxListsItsBuiltInsWhileTheSettingsCannotBeRead()
    {
        new ToolboxSettings(settings).Change(ToolboxSettings.NoProject, [], ["wpf:Button"], Toolbox.IsBuiltIn);
        await using TestServer server = await TestServer.StartAsync(settingsDir: settings);
        using Peer designer = await Peer.ConnectAsync(server);
        int documentId = await OpenAsync(designer);
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            JsonElement[] items = await ListAsync(designer, documentId);
            Assert.Contains(items, i => i.GetProperty("id").GetString() == "wpf:Button");
        }

        Assert.DoesNotContain(await ListAsync(designer, documentId), i => i.GetProperty("id").GetString() == "wpf:Button");
    }

    // Two servers (two instances on one folder) saving many changes at the same moment: no save fails, no temporary
    // file is left, the file is valid JSON, and every change is kept (writers take turns through a lock file).
    [Fact]
    public void ConcurrentSavesFromTwoServersAllSucceedAndAreAllKept()
    {
        ToolboxSettings[] servers = [new ToolboxSettings(settings), new ToolboxSettings(settings)];
        const int PerServer = 40;
        Parallel.For(0, servers.Length * PerServer, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
            servers[i % servers.Length].Change(Path.Combine(dir, $"P{i % 4}.csproj"), [$"wpf:Control{i}"], [], _ => false));

        Assert.Empty(Directory.GetFiles(settings, "*.tmp"));
        using JsonDocument file = JsonDocument.Parse(File.ReadAllText(FilePath));
        string[] all = [.. Enumerable.Range(0, 4).SelectMany(p => servers[0].For(Path.Combine(dir, $"P{p}.csproj")).Added)];
        Assert.Equal(servers.Length * PerServer, all.Length);
        Assert.Equal(Enumerable.Range(0, servers.Length * PerServer).Select(i => $"wpf:Control{i}").Order(), all.Order());
    }

    // A folder whose toolbox.json cannot be written: toolbox/choose says why (not the generic failure), the toolbox
    // still lists, and nothing is half written.
    [Fact]
    public async Task ASettingsFolderThatCannotBeWrittenFailsTheChoiceWithAReason()
    {
        Directory.CreateDirectory(FilePath); // a folder where the file should be
        Assert.Throws<ToolboxSettingsException>(() => new ToolboxSettings(settings).Change(ToolboxSettings.NoProject, ["project:Lib:Lib.Dial"], [], Toolbox.IsBuiltIn));

        await using TestServer server = await TestServer.StartAsync(settingsDir: settings);
        using Peer designer = await Peer.ConnectAsync(server);
        int documentId = await OpenAsync(designer);
        InvalidOperationException e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}},"remove":["wpf:Slider"]}"""));
        Assert.Contains("could not be saved", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("See the server log", e.Message, StringComparison.Ordinal);
        Assert.Contains(await ListAsync(designer, documentId), i => i.GetProperty("id").GetString() == "wpf:Button");
        Assert.Empty(Directory.GetFiles(settings, "*.tmp"));
    }

    // A referenced control chosen earlier whose assembly the project no longer references: Choose Items still lists it
    // as chosen, so it can be taken out, and removing it is allowed; adding an unknown id is still refused.
    [Fact]
    public async Task AStoredChoiceThatIsNoLongerOfferedCanBeRemoved()
    {
        const string Gone = "project:Gone.Controls:Gone.Controls.Dial";
        File.WriteAllText(FilePath, $$"""{ "projects": { "": { "added": ["{{Gone}}", "project:Lib:Lib.Dial"], "removed": [] } } }""");
        await using TestServer server = await TestServer.StartAsync(settingsDir: settings);
        using Peer designer = await Peer.ConnectAsync(server);
        int documentId = await OpenAsync(designer);

        JsonElement[] offered = [.. (await designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("controls").EnumerateArray()];
        JsonElement gone = Assert.Single(offered, c => c.GetProperty("id").GetString() == Gone);
        Assert.True(gone.GetProperty("chosen").GetBoolean());
        Assert.Equal("Dial", gone.GetProperty("displayName").GetString());
        Assert.Equal("Gone.Controls.Dial", gone.GetProperty("typeName").GetString());
        Assert.Equal("Gone.Controls", gone.GetProperty("assemblyName").GetString());
        Assert.DoesNotContain(await ListAsync(designer, documentId), i => i.GetProperty("id").GetString() == Gone);

        Assert.Equal(-32602, await designer.ErrorOf("toolbox/choose", $$$"""{"documentId":{{{documentId}}},"add":["project:Other:Other.Gizmo"]}"""));
        Assert.Equal(-32602, await designer.ErrorOf("toolbox/choose", $$$"""{"documentId":{{{documentId}}},"remove":["project:Other:Other.Gizmo"]}"""));

        JsonElement[] after = [.. (await designer.Request("toolbox/choose", $$$"""{"documentId":{{{documentId}}},"remove":["{{{Gone}}}"]}""")).GetProperty("controls").EnumerateArray()];
        Assert.DoesNotContain(after, c => c.GetProperty("id").GetString() == Gone);
        Assert.Equal(["project:Lib:Lib.Dial"], new ToolboxSettings(settings).For(ToolboxSettings.NoProject).Added);
    }

    [Fact]
    public void TheDefaultFolderIsNeverRelative()
    {
        string temp = Path.GetTempPath();
        string home = OperatingSystem.IsWindows() ? @"C:\Users\me" : "/home/me";
        string local = OperatingSystem.IsWindows() ? @"C:\Users\me\AppData\Local" : "/home/me/.local/share";
        string xdg = OperatingSystem.IsWindows() ? @"D:\data" : "/data";

        Assert.Equal(Path.Combine(local, "WpfNT.Designer"), ToolboxSettings.DefaultDirectory(local, xdg, home, temp));
        Assert.Equal(Path.Combine(xdg, "WpfNT.Designer"), ToolboxSettings.DefaultDirectory("", xdg, home, temp));
        Assert.Equal(Path.Combine(home, ".local", "share", "WpfNT.Designer"), ToolboxSettings.DefaultDirectory("", "relative/data", home, temp));
        Assert.Equal(Path.Combine(home, ".local", "share", "WpfNT.Designer"), ToolboxSettings.DefaultDirectory(null, null, home, temp));
        Assert.Equal(Path.Combine(temp, "WpfNT.Designer"), ToolboxSettings.DefaultDirectory("", "", "", temp));
        Assert.Equal(Path.Combine(temp, "WpfNT.Designer"), ToolboxSettings.DefaultDirectory("AppData", "data", "me", temp));
        Assert.True(Path.IsPathFullyQualified(ToolboxSettings.DefaultDirectory()));
    }

    private async Task<int> OpenAsync(Peer designer)
    {
        string file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, View.ReplaceLineEndings("\n"));
        return (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
    }

    private static async Task<JsonElement[]> ListAsync(Peer designer, int documentId) =>
        [.. (await designer.Request("toolbox/list", $$$"""{"documentId":{{{documentId}}}}""")).GetProperty("items").EnumerateArray()];
}

internal sealed class CapturingLogger : ILogger
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Entries)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
