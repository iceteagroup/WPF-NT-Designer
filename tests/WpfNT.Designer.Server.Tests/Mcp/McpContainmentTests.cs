// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Server.Tests.Mcp;

/// <summary>
/// open_document opens files of the user's projects only (the folder of a document the user opened, or its project's
/// folder): not a file elsewhere, and not through a link inside the project that leads out of it.
/// </summary>
public sealed class McpContainmentTests
{
    private const string Other = """
        <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     Width="200" Height="100">
            <StackPanel x:Name="panel"/>
        </UserControl>
        """;

    [Fact]
    public async Task AFileOutsideTheProjectIsRefused()
    {
        await using McpFixture mcp = await McpFixture.StartAsync();
        string outside = Directory.CreateTempSubdirectory("designer-outside-").FullName;
        try
        {
            string file = Path.Combine(outside, "Outside.xaml");
            await File.WriteAllTextAsync(file, Other);
            Assert.Contains("outside the user's project", await mcp.Error("wpf_open_document", new { path = file }), StringComparison.Ordinal);
            Assert.Contains("outside the user's project", await mcp.Error("wpf_open_document", new { path = Path.Combine(mcp.Dir, "..", Path.GetFileName(outside), "Outside.xaml") }), StringComparison.Ordinal);

            // A file of the project opens.
            string inside = Path.Combine(mcp.Dir, "Sub", "Inside.xaml");
            Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
            await File.WriteAllTextAsync(inside, Other);
            await mcp.Call("wpf_open_document", new { path = inside });
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task ALinkThatLeadsOutOfTheProjectIsRefused()
    {
        await using McpFixture mcp = await McpFixture.StartAsync();
        string outside = Directory.CreateTempSubdirectory("designer-outside-").FullName;
        try
        {
            string target = Path.Combine(outside, "Target.xaml");
            await File.WriteAllTextAsync(target, Other);
            string fileLink = Path.Combine(mcp.Dir, "Linked.xaml");
            string folderLink = Path.Combine(mcp.Dir, "LinkedFolder");
            try
            {
                File.CreateSymbolicLink(fileLink, target);
                Directory.CreateSymbolicLink(folderLink, outside);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return; // no right to make links (Windows without developer mode)
            }

            Assert.Contains("leads to", await mcp.Error("wpf_open_document", new { path = fileLink }), StringComparison.Ordinal);
            Assert.Contains("leads to", await mcp.Error("wpf_open_document", new { path = Path.Combine(folderLink, "Target.xaml") }), StringComparison.Ordinal);
            Assert.Equal(Other, await File.ReadAllTextAsync(target));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }
}
