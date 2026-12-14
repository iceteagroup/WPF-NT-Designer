// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using Microsoft.Extensions.Logging;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Tests;

public sealed class ServerOptionsTests
{
    [Fact]
    public void Defaults()
    {
        (ServerOptions? options, string? error) = ServerOptions.Parse([]);
        Assert.Null(error);
        Assert.Equal(HostKind.Standalone, options!.Host);
        Assert.Equal(0, options.Port);
        Assert.Equal(LogLevel.Information, options.LogLevel);
        Assert.False(options.NoBrowser);
    }

    [Fact]
    public void ParsesEverySwitch()
    {
        string file = Path.GetTempFileName();
        try
        {
            (ServerOptions? o, string? error) = ServerOptions.Parse(
            [
                "--host", "vscode", "--port", "5123", "--project", file, "--file", file, "--parent-pid", "42",
                "--log", "server.log", "--log-level", "debug", "--client-dir", "client", "--no-browser",
                "--settings-dir", "settings",
            ]);
            Assert.Null(error);
            Assert.Equal(HostKind.VSCode, o!.Host);
            Assert.Equal(5123, o.Port);
            Assert.Equal(Path.GetFullPath(file), o.Project);
            Assert.Equal(Path.GetFullPath(file), o.File);
            Assert.Equal(42, o.ParentPid);
            Assert.Equal(Path.GetFullPath("server.log"), o.LogPath);
            Assert.Equal(LogLevel.Debug, o.LogLevel);
            Assert.Equal(Path.GetFullPath("client"), o.ClientDir);
            Assert.True(o.NoBrowser);
            Assert.Equal(Path.GetFullPath("settings"), o.SettingsDir);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ParsesTheSnappingSwitches()
    {
        Assert.Equal(new DesignerOptions { SnapToGrid = false, SnapToSnapLines = true, ShowGrid = false, GridSize = 8, Version = 0 }, ServerOptions.Parse([]).Options!.Designer);
        (ServerOptions? o, string? error) = ServerOptions.Parse(["--snap-to-grid", "--no-snaplines", "--show-grid", "--grid-size", "12.5"]);
        Assert.Null(error);
        Assert.Equal(new DesignerOptions { SnapToGrid = true, SnapToSnapLines = false, ShowGrid = true, GridSize = 12.5, Version = 0 }, o!.Designer);
        Assert.StartsWith("--grid-size must be", ServerOptions.Parse(["--grid-size", "1"]).Error, StringComparison.Ordinal);
        Assert.StartsWith("--grid-size must be", ServerOptions.Parse(["--grid-size", "NaN"]).Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vs", HostKind.VisualStudio)]
    [InlineData("vscode", HostKind.VSCode)]
    [InlineData("rider", HostKind.Rider)]
    [InlineData("standalone", HostKind.Standalone)]
    public void ParsesHosts(string value, HostKind expected) =>
        Assert.Equal(expected, ServerOptions.Parse(["--host", value]).Options!.Host);

    [Theory]
    [InlineData(new[] { "--host", "eclipse" }, "--host must be")]
    [InlineData(new[] { "--port", "70000" }, "--port must be")]
    [InlineData(new[] { "--port", "-1" }, "--port must be")]
    [InlineData(new[] { "--port", "x" }, "--port must be")]
    [InlineData(new[] { "--port" }, "--port needs a value")]
    [InlineData(new[] { "--file", "/no/such/file.xaml" }, "does not exist")]
    [InlineData(new[] { "--project", "/no/such/app.csproj" }, "does not exist")]
    [InlineData(new[] { "--parent-pid", "0" }, "--parent-pid must be")]
    [InlineData(new[] { "--log-level", "loud" }, "--log-level must be")]
    [InlineData(new[] { "--frobnicate", "1" }, "Unknown option")]
    [InlineData(new[] { "stray" }, "Unexpected argument")]
    [InlineData(new[] { "--port", "1", "--port", "2" }, "more than once")]
    public void RejectsBadArguments(string[] args, string message)
    {
        (ServerOptions? options, string? error) = ServerOptions.Parse(args);
        Assert.Null(options);
        Assert.Contains(message, error, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderAndFrameSwitches()
    {
        (ServerOptions? o, string? error) = ServerOptions.Parse(
            ["--file", "sample:basic", "--render-out", "x.bgra", "--render-scale", "1.5", "--render-size", "320x200", "--frame-compression", "none"]);
        Assert.Null(error);
        Assert.Equal("sample:basic", o!.File);
        Assert.Equal(Path.GetFullPath("x.bgra"), o.RenderOut);
        Assert.Equal(1.5, o.RenderScale);
        Assert.Equal((320d, 200d), o.RenderSize);
        Assert.False(o.FrameCompression);

        Assert.Equal("type:CustomControls.Badge", ServerOptions.Parse(["--file", "type:CustomControls.Badge"]).Options!.File);
        Assert.Contains("needs --file", ServerOptions.Parse(["--render-out", "x.bgra"]).Error, StringComparison.Ordinal);
        Assert.Contains("--render-size must be", ServerOptions.Parse(["--render-size", "12"]).Error, StringComparison.Ordinal);
        Assert.Contains("--render-scale must be", ServerOptions.Parse(["--render-scale", "100"]).Error, StringComparison.Ordinal);
        Assert.Contains("--frame-compression must be", ServerOptions.Parse(["--frame-compression", "zip"]).Error, StringComparison.Ordinal);
    }

    [Fact]
    public void McpRegistersTheLauncherUnlessTurnedOff()
    {
        Assert.False(new ServerOptions().Mcp);
        Assert.True(new ServerOptions().McpRegister);
        ServerOptions o = ServerOptions.Parse(["--mcp", "--no-mcp-register"]).Options!;
        Assert.True(o.Mcp);
        Assert.False(o.McpRegister);
        Assert.True(o.McpHeadless);
        Assert.False(ServerOptions.Parse(["--mcp", "--no-mcp-headless"]).Options!.McpHeadless);
    }

    [Fact]
    public void Help() => Assert.True(ServerOptions.Parse(["--help"]).Options!.Help);
}
