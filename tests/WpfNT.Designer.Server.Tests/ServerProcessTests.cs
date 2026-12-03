// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Text.Json;

namespace WpfNT.Designer.Server.Tests;

/// <summary>Runs the built server as a real process, as an IDE adapter would.</summary>
public sealed class ServerProcessTests : IDisposable
{
    private static readonly string ServerDll = typeof(ServerProcessTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ServerDll").Value!;

    private readonly string clientDir;
    private readonly List<ServerProcess> processes = [];

    public ServerProcessTests()
    {
        clientDir = Directory.CreateTempSubdirectory("designer-client-").FullName;
        File.WriteAllText(Path.Combine(clientDir, "index.html"), "<!doctype html>");
    }

    [Fact]
    public async Task PrintsStartupJsonAsTheFirstLine()
    {
        ServerProcess server = Start("--host", "standalone", "--port", "0", "--no-browser", "--client-dir", clientDir);
        JsonElement startup = JsonDocument.Parse(await server.FirstLineAsync()).RootElement;
        int port = startup.GetProperty("port").GetInt32();
        Assert.InRange(port, 1, 65535);
        var url = new Uri(startup.GetProperty("url").GetString()!);
        Assert.Equal("127.0.0.1", url.Host);
        Assert.Equal(port, url.Port);
        Assert.Matches("^\\?token=[A-Za-z0-9_-]{43}$", url.Query);
    }

    [Fact]
    public async Task UsesTheTokenFromTheEnvironment()
    {
        ServerProcess server = Start(["--port", "0", "--no-browser", "--client-dir", clientDir], token: "host-token-0123456789abcdef");
        JsonElement startup = JsonDocument.Parse(await server.FirstLineAsync()).RootElement;
        Assert.EndsWith("?token=host-token-0123456789abcdef", startup.GetProperty("url").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheVSCodeHostNeedsTheHostTokenAndServesNoClient()
    {
        ServerProcess without = Start("--host", "vscode", "--port", "0");
        Assert.Equal(2, await without.ExitAsync());
        Assert.Contains("WPFNT_DESIGNER_TOKEN", without.Stderr, StringComparison.Ordinal);

        ServerProcess server = Start(["--host", "vscode", "--port", "0"], token: "host-token-0123456789abcdef");
        JsonElement startup = JsonDocument.Parse(await server.FirstLineAsync()).RootElement;
        Assert.InRange(startup.GetProperty("port").GetInt32(), 1, 65535);
        Assert.False(startup.TryGetProperty("url", out _));
    }

    [Fact]
    public async Task TheRiderHostNeedsTheHostTokenAndServesTheClient()
    {
        ServerProcess without = Start("--host", "rider", "--port", "0", "--client-dir", clientDir);
        Assert.Equal(2, await without.ExitAsync());
        Assert.Contains("WPFNT_DESIGNER_TOKEN", without.Stderr, StringComparison.Ordinal);

        // The frontend loads the client from the server; no browser is opened, even without --no-browser.
        ServerProcess server = Start(["--host", "rider", "--port", "0", "--client-dir", clientDir], token: "host-token-0123456789abcdef");
        JsonElement startup = JsonDocument.Parse(await server.FirstLineAsync()).RootElement;
        Assert.EndsWith("?token=host-token-0123456789abcdef", startup.GetProperty("url").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheVisualStudioHostNeedsTheHostTokenAndServesTheClient()
    {
        ServerProcess without = Start("--host", "vs", "--port", "0", "--client-dir", clientDir);
        Assert.Equal(2, await without.ExitAsync());
        Assert.Contains("WPFNT_DESIGNER_TOKEN", without.Stderr, StringComparison.Ordinal);

        ServerProcess server = Start(["--host", "vs", "--port", "0", "--client-dir", clientDir], token: "host-token-0123456789abcdef");
        JsonElement startup = JsonDocument.Parse(await server.FirstLineAsync()).RootElement;
        Assert.EndsWith("?token=host-token-0123456789abcdef", startup.GetProperty("url").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UsageErrorsExitWithCode2()
    {
        ServerProcess server = Start("--port", "nope");
        int exitCode = await server.ExitAsync();
        string stderr = server.Stderr;
        Assert.Equal(2, exitCode);
        Assert.Contains("--port must be", stderr, StringComparison.Ordinal);
        Assert.Contains("Usage:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExitsWhenTheParentProcessExits()
    {
        ServerProcess parent = Start("--port", "0", "--no-browser", "--client-dir", clientDir);
        await parent.FirstLineAsync();
        ServerProcess child = Start("--port", "0", "--no-browser", "--client-dir", clientDir, "--parent-pid", parent.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await child.FirstLineAsync();

        parent.Kill();
        Assert.Equal(0, await child.ExitAsync(TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task WritesTheLogFile()
    {
        string log = Path.Combine(clientDir, "logs", "server.log");
        ServerProcess server = Start("--port", "0", "--no-browser", "--client-dir", clientDir, "--log", log);
        await server.FirstLineAsync();
        server.Kill();
        await server.ExitAsync();
        Assert.Contains("Listening on 127.0.0.1:", await File.ReadAllTextAsync(log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenderOutWritesTheSurfacePixels()
    {
        string output = Path.Combine(clientDir, "basic.bgra");
        ServerProcess server = Start("--file", "sample:basic", "--render-out", output, "--render-scale", "2", "--render-size", "100x50");
        Assert.Equal(0, await server.ExitAsync(TimeSpan.FromSeconds(60)));
        byte[] data = await File.ReadAllBytesAsync(output);
        Assert.Equal("BGRA"u8.ToArray(), data[..4]);
        Assert.Equal(200, BitConverter.ToInt32(data, 4));
        Assert.Equal(100, BitConverter.ToInt32(data, 8));
        Assert.Equal(12 + (200 * 100 * 4), data.Length);
    }

    [Fact]
    public async Task WpfNtRendersDropShadowAndBlurEffects()
    {
        // Phase 16n's Effect editor depends on WPF NT drawing effects: a red square on white, without and with each one.
        async Task<byte[]> Render(string effect)
        {
            string name = Path.Combine(clientDir, $"effect{effect.Length}.xaml");
            await File.WriteAllTextAsync(name, $"""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="200" Background="White">
                    <Border Width="80" Height="80" Background="Red">{effect}</Border>
                </Grid>
                """);
            string output = name + ".bgra";
            ServerProcess server = Start("--file", name, "--render-out", output);
            Assert.Equal(0, await server.ExitAsync(TimeSpan.FromSeconds(60)));
            return (await File.ReadAllBytesAsync(output))[12..];
        }

        static (byte B, byte G, byte R) Pixel(byte[] data, int x, int y) => (data[((y * 200) + x) * 4], data[(((y * 200) + x) * 4) + 1], data[(((y * 200) + x) * 4) + 2]);

        byte[] plain = await Render(string.Empty);
        byte[] shadow = await Render("<Border.Effect><DropShadowEffect ShadowDepth=\"10\" BlurRadius=\"0\" Color=\"Black\"/></Border.Effect>");
        byte[] blur = await Render("<Border.Effect><BlurEffect Radius=\"10\"/></Border.Effect>");

        // The square covers 60..140; the shadow falls down and to the right of it, the blur spreads its edge outwards.
        Assert.Equal((255, 255, 255), Pixel(plain, 145, 145));
        Assert.Equal((0, 0, 0), Pixel(shadow, 145, 145));
        Assert.Equal((255, 255, 255), Pixel(plain, 57, 100));
        (byte b, byte g, byte r) = Pixel(blur, 57, 100);
        Assert.True(r == 255 && g < 250 && b < 250, $"The blur did not spread: {r},{g},{b}.");
    }

    public void Dispose()
    {
        foreach (ServerProcess p in processes)
        {
            p.Dispose();
        }

        Directory.Delete(clientDir, recursive: true);
    }

    private ServerProcess Start(params string[] args) => Start(args, token: null);

    private ServerProcess Start(string[] args, string? token)
    {
        var server = new ServerProcess(ServerDll, args, token);
        processes.Add(server);
        return server;
    }
}

/// <summary>
/// A server process whose output is read with events (never blocking reads on the pipes), so a test cannot hang on
/// a read: every wait has a timeout and reports the server's stderr.
/// </summary>
internal sealed class ServerProcess : IDisposable
{
    private readonly System.Diagnostics.Process process;
    private readonly TaskCompletionSource<string> firstLine = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly System.Text.StringBuilder stderr = new();

    public ServerProcess(string serverDll, string[] args, string? token)
    {
        var info = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(serverDll);
        foreach (string a in args)
        {
            info.ArgumentList.Add(a);
        }

        info.Environment.Remove("WPFNT_DESIGNER_TOKEN");
        if (token is not null)
        {
            info.Environment["WPFNT_DESIGNER_TOKEN"] = token;
        }

        process = new System.Diagnostics.Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                firstLine.TrySetResult(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (stderr)
                {
                    stderr.AppendLine(e.Data);
                }
            }
        };
        process.Exited += (_, _) =>
        {
            // Let the output events drain before reporting the exit.
            process.WaitForExit();
            firstLine.TrySetException(new InvalidOperationException("The server exited before printing its startup line. stderr:\n" + Stderr));
            exited.TrySetResult(process.ExitCode);
        };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public int Id => process.Id;

    public string Stderr
    {
        get
        {
            lock (stderr)
            {
                return stderr.ToString();
            }
        }
    }

    public async Task<string> FirstLineAsync()
    {
        Task done = await Task.WhenAny(firstLine.Task, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.True(done == firstLine.Task, "The server printed no startup line within 30 s. stderr:\n" + Stderr);
        return await firstLine.Task;
    }

    public async Task<int> ExitAsync(TimeSpan? timeout = null)
    {
        Task done = await Task.WhenAny(exited.Task, Task.Delay(timeout ?? TimeSpan.FromSeconds(30)));
        Assert.True(done == exited.Task, "The server did not exit in time. stderr:\n" + Stderr);
        return await exited.Task;
    }

    public void Kill() => process.Kill();

    public void Dispose()
    {
        if (!process.HasExited)
        {
            process.Kill();
            process.WaitForExit(10_000);
        }

        process.Dispose();
    }
}
